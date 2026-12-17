// Rubber Band pitch shifting (offline mode: study the whole song, then shift it).

namespace Mp3Tuner.Core;

/// <summary>One Rubber Band stretcher with its own unmanaged per-channel buffers.</summary>
internal sealed unsafe class RubberBandStretcher : IDisposable
{
    public readonly int Channels;
    public readonly int MaxFrames;
    private IntPtr state;
    private readonly float*[] inPtrs, outPtrs;

    public RubberBandStretcher(int sampleRate, int channels, int options, double pitchScale, int maxFrames)
    {
        Channels = channels;
        MaxFrames = maxFrames;
        state = Native.rubberband_new((uint)sampleRate, (uint)channels, options, 1.0, pitchScale);
        if (state == IntPtr.Zero) throw new InvalidOperationException("Rubber Band could not be started.");
        Native.rubberband_set_max_process_size(state, (uint)maxFrames);
        inPtrs = new float*[channels];
        outPtrs = new float*[channels];
        for (int c = 0; c < channels; c++)
        {
            inPtrs[c] = (float*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)maxFrames, sizeof(float));
            outPtrs[c] = (float*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)maxFrames, sizeof(float));
        }
    }

    public int EngineVersion => Native.rubberband_get_engine_version(state);

    public void Study(float[][] planes, int frames, bool final)
    {
        CopyIn(planes, frames);
        fixed (float** p = inPtrs) Native.rubberband_study(state, p, (uint)frames, final ? 1 : 0);
    }

    public void Process(float[][] planes, int frames, bool final)
    {
        CopyIn(planes, frames);
        fixed (float** p = inPtrs) Native.rubberband_process(state, p, (uint)frames, final ? 1 : 0);
    }

    /// <summary>Frames ready to retrieve; -1 when everything has been delivered.</summary>
    public int Available() => Native.rubberband_available(state);

    public int Retrieve(float[][] planes, int frames)
    {
        int n;
        fixed (float** p = outPtrs) n = (int)Native.rubberband_retrieve(state, p, (uint)Math.Min(frames, MaxFrames));
        for (int c = 0; c < Channels; c++) new ReadOnlySpan<float>(outPtrs[c], n).CopyTo(planes[c]);
        return n;
    }

    private void CopyIn(float[][] planes, int frames)
    {
        if (frames > MaxFrames) throw new ArgumentOutOfRangeException(nameof(frames));
        for (int c = 0; c < Channels; c++) planes[c].AsSpan(0, frames).CopyTo(new Span<float>(inPtrs[c], frames));
    }

    public void Dispose()
    {
        if (state != IntPtr.Zero) Native.rubberband_delete(state);
        state = IntPtr.Zero;
        for (int c = 0; c < Channels; c++)
        {
            if (inPtrs[c] != null) System.Runtime.InteropServices.NativeMemory.Free(inPtrs[c]);
            if (outPtrs[c] != null) System.Runtime.InteropServices.NativeMemory.Free(outPtrs[c]);
            inPtrs[c] = outPtrs[c] = null;
        }
        GC.SuppressFinalize(this);
    }

    ~RubberBandStretcher() => Dispose();
}

/// <summary>
/// Offline Rubber Band pitch shift. Reads the song once to "study" it, then again to shift it,
/// which gives the best quality and output that lines up exactly with the original.
/// </summary>
internal sealed class PitchShiftSource : ISampleSource, IDisposable
{
    private const int Chunk = 8192;
    private readonly ISampleSource source;
    private readonly RubberBandStretcher stretcher;
    private readonly CancellationToken cancel;
    private readonly float[][] inPlanes, outPlanes;
    private readonly float[] interleaved;
    private float[] queue = [];
    private int queueStart, queueCount;
    private bool inputDone, finished;

    public int SampleRate { get; }
    public int Channels { get; }
    /// <summary>Exact length of the song in frames, counted during the study pass.</summary>
    public long SourceFrames { get; }

    public PitchShiftSource(Func<ISampleSource> openSource, double pitchScale, bool preserveFormants, CancellationToken cancel)
    {
        this.cancel = cancel;
        var studySource = openSource();
        SampleRate = studySource.SampleRate;
        Channels = studySource.Channels;
        // R2 engine with mixed transients: measured to hold notes within ~0.04 cents.
        // (The R3 "finer" engine drifted 2-6 cents on notes with drum hits, so it isn't used.)
        int options = Native.ProcessOffline | Native.TransientsMixed | Native.ChannelsTogether |
                      (preserveFormants ? Native.FormantPreserved : 0);
        stretcher = new RubberBandStretcher(SampleRate, Channels, options, pitchScale, Chunk);
        inPlanes = Enumerable.Range(0, Channels).Select(_ => new float[Chunk]).ToArray();
        outPlanes = Enumerable.Range(0, Channels).Select(_ => new float[Chunk]).ToArray();
        interleaved = new float[Chunk * Channels];
        try
        {
            while (true)                                  // pass 1: study the whole song
            {
                cancel.ThrowIfCancellationRequested();
                int n = ReadChunk(studySource);
                SourceFrames += n;
                stretcher.Study(inPlanes, n, final: n == 0);
                if (n == 0) break;
            }
        }
        finally
        {
            (studySource as IDisposable)?.Dispose();
        }
        source = openSource();                            // pass 2 reads a fresh copy
    }

    public int EngineVersion => stretcher.EngineVersion;

    private int ReadChunk(ISampleSource src)
    {
        int got = src.ReadFully(interleaved, 0, interleaved.Length);
        int frames = got / Channels;
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < Channels; c++)
                inPlanes[c][i] = interleaved[i * Channels + c];
        return frames;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        count -= count % Channels;
        while (queueCount < count && !finished)
        {
            cancel.ThrowIfCancellationRequested();
            int avail = stretcher.Available();
            if (avail > 0)
                Enqueue(stretcher.Retrieve(outPlanes, Math.Min(avail, Chunk)));
            else if (avail < 0 || inputDone)
                finished = true;
            else
            {
                int n = ReadChunk(source);
                if (n == 0) inputDone = true;
                stretcher.Process(inPlanes, n, final: n == 0);
            }
        }
        int take = Math.Min(count, queueCount);
        Array.Copy(queue, queueStart, buffer, offset, take);
        queueStart += take;
        queueCount -= take;
        return take;
    }

    private void Enqueue(int frames)
    {
        int needed = queueCount + frames * Channels;
        if (queueStart + needed > queue.Length)
        {
            var bigger = new float[Math.Max(needed * 2, 65536)];
            Array.Copy(queue, queueStart, bigger, 0, queueCount);
            queue = bigger;
            queueStart = 0;
        }
        int w = queueStart + queueCount;
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < Channels; c++)
                queue[w + i * Channels + c] = outPlanes[c][i];
        queueCount += frames * Channels;
    }

    public void Dispose()
    {
        stretcher.Dispose();
        (source as IDisposable)?.Dispose();
    }
}
