' Core pitch-shifting logic for mp3_tuner. No UI code here, and no external programs.
'
'   Reading:   NAudio (MP3 through Windows' MP3 decoder, WAV directly)
'   Shifting:  Rubber Band Library, offline mode, "finer" (R3) engine. An FFT phase vocoder that
'              changes pitch while keeping tempo and length; offline mode also means no delay.
'              "Tape" mode just resamples, so speed and pitch change together.
'   Writing:   WAV directly (same bit depth as the original); MP3 through Windows' MP3 encoder
'              (Media Foundation), with the original's ID3 tags and cover art copied over.

Imports System.Globalization
Imports System.IO
Imports System.Threading
Imports NAudio.MediaFoundation
Imports NAudio.Wave
Imports NAudio.Wave.SampleProviders

Public Enum ShiftMode
    PitchOnly   ' keep speed, change pitch (Rubber Band)
    Tape        ' speed and pitch change together (resample)
End Enum

Public Class AudioInfo
    Public Property Duration As Double      ' seconds
    Public Property Frames As Long          ' samples per channel
    Public Property SampleRate As Integer   ' Hz
    Public Property Channels As Integer
    Public Property BitRate As Integer      ' MP3 bits per second, 0 if unknown
    Public Property BitsPerSample As Integer ' WAV: 8/16/24/32
    Public Property IsFloat As Boolean       ' WAV stored as 32-bit float
    Public Property IsMp3 As Boolean
End Class

''' <summary>The shift chosen in the main window, captured when processing starts.</summary>
Public Class ShiftSettings
    Public Property Cents As Double
    Public Property Mode As ShiftMode
    Public Property PreserveFormants As Boolean

    Public Overrides Function ToString() As String
        Dim text = $"{Tuner.DescribeShift(Cents)}  ({Tuner.IntervalName(Tuner.SplitCents(Cents).Semis)})"
        text &= If(Mode = ShiftMode.Tape, ", tape style (speed changes)", ", keep speed")
        If Mode = ShiftMode.PitchOnly AndAlso PreserveFormants Then text &= ", preserve formants"
        Return text
    End Function
End Class

Public Module Tuner

    Private ReadOnly Inv As CultureInfo = CultureInfo.InvariantCulture
    Private Const ChunkFrames = 16384

    Public ReadOnly SupportedExtensions As String() = {".mp3", ".wav"}

    Public ReadOnly KeyNames As String() =
        {"C", "C♯/D♭", "D", "E♭", "E", "F", "F♯/G♭", "G", "A♭", "A", "B♭", "B"}

    Private ReadOnly IntervalNames As String() =
        {"unison", "half step (minor 2nd)", "whole step (major 2nd)", "minor 3rd",
         "major 3rd", "perfect 4th", "tritone", "perfect 5th", "minor 6th",
         "major 6th", "minor 7th", "major 7th"}

    ' ------------------------------------------------------------ maths

    Public Function CentsToRatio(cents As Double) As Double
        Return Math.Pow(2.0, cents / 1200.0)
    End Function

    Public Function HzToCents(targetHz As Double, Optional referenceHz As Double = 440.0) As Double
        Return 1200.0 * Math.Log2(targetHz / referenceHz)
    End Function

    ''' <summary>Split a total shift into whole semitones and leftover cents (-50..+50).</summary>
    Public Function SplitCents(cents As Double) As (Semis As Integer, Fine As Double)
        Dim semis = CInt(Math.Round(cents / 100.0, MidpointRounding.AwayFromZero))
        Return (semis, Math.Round(cents - semis * 100.0, 2))
    End Function

    Public Function IntervalName(semis As Integer) As String
        If semis = 0 Then Return "No change"
        Dim octaves = Math.Abs(semis) \ 12
        Dim rest = Math.Abs(semis) Mod 12
        Dim parts As New List(Of String)
        If octaves = 1 Then parts.Add("an octave")
        If octaves > 1 Then parts.Add($"{octaves} octaves")
        If rest > 0 Then parts.Add("a " & IntervalNames(rest))
        Return If(semis > 0, "Up ", "Down ") & String.Join(" + ", parts)
    End Function

    Public Function DescribeShift(cents As Double) As String
        Dim s = SplitCents(cents)
        Dim text = $"{s.Semis:+0;-0;0} semitone{If(Math.Abs(s.Semis) = 1, "", "s")}"
        If s.Fine <> 0 Then text &= $" {s.Fine.ToString("+0.00;-0.00", Inv)} cents"
        Return text
    End Function

    Public Function NewKey(key As String, semis As Integer) As String
        Dim i = Array.IndexOf(KeyNames, key)
        If i < 0 Then Return Nothing
        Return KeyNames(((i + semis) Mod 12 + 12) Mod 12)
    End Function

    ''' <summary>Nearest note name for a frequency, e.g. "A4 +3¢".</summary>
    Public Function NoteName(hz As Double) As String
        If hz <= 0 Then Return ""
        Dim midi = 69 + 12 * Math.Log2(hz / 440.0)
        Dim n = CInt(Math.Round(midi))
        Dim cents = CInt(Math.Round((midi - n) * 100))
        Dim names = {"C", "C♯", "D", "E♭", "E", "F", "F♯", "G", "A♭", "A", "B♭", "B"}
        Return $"{names(((n Mod 12) + 12) Mod 12)}{n \ 12 - 1} {cents:+0;-0;±0}¢"
    End Function

    ' ------------------------------------------------------------ file info

    Public Function IsSupported(path As String) As Boolean
        Return SupportedExtensions.Contains(IO.Path.GetExtension(path).ToLowerInvariant())
    End Function

    Private Function IsMp3Path(path As String) As Boolean
        Return IO.Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>Open a song as 32-bit float samples (interleaved).</summary>
    Public Function OpenReader(path As String) As AudioFileReader
        Try
            Return New AudioFileReader(path)
        Catch ex As Exception When Not TypeOf ex Is FileNotFoundException
            Throw New InvalidDataException($"Could not read {IO.Path.GetFileName(path)}: {ex.Message}", ex)
        End Try
    End Function

    ''' <summary>KSDATAFORMAT_SUBTYPE_IEEE_FLOAT: marks an "extensible" WAV as 32-bit float.</summary>
    Private ReadOnly IeeeFloatSubFormat As New Guid("00000003-0000-0010-8000-00aa00389b71")

    Public Function Probe(path As String) As AudioInfo
        Dim info As New AudioInfo With {.IsMp3 = IsMp3Path(path)}
        Using r = OpenReader(path)
            info.SampleRate = r.WaveFormat.SampleRate
            info.Channels = r.WaveFormat.Channels
            info.Frames = r.Length \ (4L * info.Channels)
            info.Duration = info.Frames / CDbl(info.SampleRate)
        End Using
        If info.IsMp3 Then
            Using m As New Mp3FileReader(path)
                info.BitRate = m.Mp3WaveFormat.AverageBytesPerSecond * 8
            End Using
        Else
            Using w As New WaveFileReader(path)
                Dim fmt = w.WaveFormat
                info.BitsPerSample = fmt.BitsPerSample
                info.IsFloat = fmt.Encoding = WaveFormatEncoding.IeeeFloat OrElse
                    (TypeOf fmt Is WaveFormatExtensible AndAlso
                     DirectCast(fmt, WaveFormatExtensible).SubFormat = IeeeFloatSubFormat)
            End Using
        End If
        Return info
    End Function

    ''' <summary>Tape mode shortens/lengthens the song; pitch-only keeps its exact length.</summary>
    Public Function OutputDuration(duration As Double, cents As Double, mode As ShiftMode) As Double
        Return If(mode = ShiftMode.Tape, duration / CentsToRatio(cents), duration)
    End Function

    ''' <summary>Nearest standard MP3 bitrate to the source (320k if unknown).</summary>
    Public Function ChooseBitrate(bitRate As Integer) As Integer
        Dim standard = {128000, 160000, 192000, 256000, 320000}
        If bitRate <= 0 Then Return 320000
        Return standard.OrderBy(Function(s) Math.Abs(s - bitRate)).First()
    End Function

    Public Function ShiftTag(cents As Double, mode As ShiftMode) As String
        Dim s = SplitCents(cents)
        Dim tag = $"{s.Semis:+0;-0;0} st"
        If s.Fine <> 0 Then tag &= $" {s.Fine.ToString("+0.00;-0.00", Inv)}c"
        If mode = ShiftMode.Tape Then tag &= " tape"
        Return tag
    End Function

    ''' <summary>Name of the subfolder (beside each song) that processed songs go into by default.</summary>
    Public Const TunedFolderName = "Tuned"

    ''' <summary>
    ''' "Music\song.mp3" -> "Music\Tuned\song (+2 st).mp3", or into outputFolder when one is given.
    ''' </summary>
    Public Function DefaultOutputPath(src As String, cents As Double, mode As ShiftMode,
                                      Optional outputFolder As String = Nothing) As String
        Dim folder = If(String.IsNullOrWhiteSpace(outputFolder),
                        Path.Combine(Path.GetDirectoryName(src), TunedFolderName), outputFolder)
        Return Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(src)} ({ShiftTag(cents, mode)}){Path.GetExtension(src).ToLowerInvariant()}")
    End Function

    ''' <summary>True for a "Tuned" output folder (skipped when searching a folder for songs).</summary>
    Public Function IsTunedFolder(folder As String) As Boolean
        Return Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)).Equals(TunedFolderName, StringComparison.OrdinalIgnoreCase)
    End Function

    Public Function SamePath(a As String, b As String) As Boolean
        Return String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase)
    End Function

    ' ------------------------------------------------------------ processing

    ''' <summary>
    ''' Build the processing chain for a song: shift (pitch or tape), optional EQ, exact length.
    ''' openSource must return a fresh reader each call (pitch mode reads the song twice: study, then process).
    ''' </summary>
    Friend Function BuildChain(openSource As Func(Of ISampleProvider), frames As Long, cents As Double, mode As ShiftMode,
                               preserveFormants As Boolean, eq As EqualizerSettings,
                               cancel As CancellationToken) As (Provider As ISampleProvider, Frames As Long, Disposables As List(Of IDisposable))
        Dim owned As New List(Of IDisposable)
        Dim provider As ISampleProvider
        Dim outFrames = frames
        If Math.Abs(cents) < 0.000001 Then
            provider = Track(openSource(), owned)
        ElseIf mode = ShiftMode.Tape Then
            Dim src = Track(openSource(), owned)
            Dim ratio = CentsToRatio(cents)
            provider = New WdlResamplingSampleProvider(New RelabelledRateProvider(src, ratio), src.WaveFormat.SampleRate)
            outFrames = CLng(Math.Round(frames / ratio))
        Else
            Dim shifter As New PitchShiftProvider(openSource, CentsToRatio(cents), preserveFormants, cancel)
            owned.Add(shifter)
            provider = shifter
            outFrames = shifter.SourceFrames      ' exact length, counted while studying
        End If
        If eq IsNot Nothing AndAlso eq.IsActive() Then provider = New EqualizerSampleProvider(provider, eq)
        Return (New ExactLengthProvider(provider, outFrames), outFrames, owned)
    End Function

    Private Function Track(p As ISampleProvider, owned As List(Of IDisposable)) As ISampleProvider
        Dim d = TryCast(p, IDisposable)
        If d IsNot Nothing Then owned.Add(d)
        Return p
    End Function

    ''' <summary>Write the shifted song. progress receives 0..1. Throws on failure or cancel.</summary>
    Public Sub Export(src As String, dst As String, cents As Double, mode As ShiftMode, info As AudioInfo,
                      Optional preserveFormants As Boolean = False,
                      Optional progress As Action(Of Double) = Nothing,
                      Optional cancel As CancellationToken = Nothing,
                      Optional eq As EqualizerSettings = Nothing)
        If SamePath(src, dst) Then Throw New ArgumentException("Output file must be different from the input file.")
        Dim chain = BuildChain(Function() OpenReader(src), info.Frames, cents, mode, preserveFormants, eq, cancel)
        Try
            Dim counted As New ProgressProvider(chain.Provider, chain.Frames, progress, cancel)
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dst)))     ' e.g. the "Tuned" folder
            ' Temp name keeps the real extension: Windows' encoder picks the format from it.
            Dim temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dst)),
                                    $"~{Path.GetFileNameWithoutExtension(dst)}.partial{Path.GetExtension(dst)}")
            Try
                If IsMp3Path(dst) Then
                    WriteMp3(temp, counted, ChooseBitrate(info.BitRate))
                    CopyTags(src, temp, dst)
                    File.Delete(temp)
                Else
                    WriteWav(temp, counted, info)
                    File.Move(temp, dst, overwrite:=True)
                End If
            Catch
                TryDelete(temp)
                Throw
            End Try
        Finally
            For Each d In chain.Disposables
                d.Dispose()
            Next
        End Try
        progress?.Invoke(1.0)
    End Sub

    ''' <summary>Write WAV in the original's sample format (16-bit, 24-bit or float).</summary>
    Friend Sub WriteWav(path As String, provider As ISampleProvider, info As AudioInfo)
        If info.IsFloat Then
            WaveFileWriter.CreateWaveFile(path, New SampleToWaveProvider(provider))
        ElseIf info.BitsPerSample >= 24 Then
            WaveFileWriter.CreateWaveFile(path, New SampleToWaveProvider24(provider))
        Else
            WaveFileWriter.CreateWaveFile16(path, provider)
        End If
    End Sub

    Private mfStarted As Boolean
    Private ReadOnly mfLock As New Object()

    ''' <summary>Encode MP3 with Windows' own encoder (Media Foundation).</summary>
    Friend Sub WriteMp3(path As String, provider As ISampleProvider, bitRate As Integer)
        SyncLock mfLock
            If Not mfStarted Then
                Try
                    MediaFoundationApi.Startup()
                Catch ex As Exception
                    Throw New InvalidOperationException(
                        "Windows' MP3 encoder isn't available. On Windows 'N' editions, install the Media Feature Pack.", ex)
                End Try
                mfStarted = True
            End If
        End SyncLock
        ' The encoder accepts 32, 44.1 or 48 kHz, mono or stereo.
        If provider.WaveFormat.Channels > 2 Then provider = New MultiplexingSampleProvider({provider}, 2)
        If Not {32000, 44100, 48000}.Contains(provider.WaveFormat.SampleRate) Then
            provider = New WdlResamplingSampleProvider(provider, 44100)
        End If
        ' The encoder puts a short silence in front of the audio. Start that much later and add
        ' the same amount of silence at the end, so the beat stays exactly where it was.
        Dim latency = Mp3Latency(provider.WaveFormat.SampleRate) * provider.WaveFormat.Channels
        If latency > 0 Then
            provider = New OffsetSampleProvider(provider) With {.SkipOverSamples = latency, .LeadOutSamples = latency}
        End If
        EncodeMp3Raw(path, provider, bitRate)
    End Sub

    Private ReadOnly latencyCache As New Dictionary(Of Integer, Integer)

    ''' <summary>How many samples Windows' MP3 encode + decode delays the audio (measured once per rate).</summary>
    Private Function Mp3Latency(sampleRate As Integer) As Integer
        SyncLock latencyCache
            Dim known As Integer
            If latencyCache.TryGetValue(sampleRate, known) Then Return known
        End SyncLock
        Dim pos = sampleRate \ 10
        Dim pulse(sampleRate \ 2 - 1) As Single              ' 0.5 s mono, one click at 0.1 s
        pulse(pos) = 0.9F
        Directory.CreateDirectory(TempFolder)
        Dim probePath = Path.Combine(TempFolder, $"latency_{Guid.NewGuid():N}.mp3")
        Dim latency = 0
        Try
            EncodeMp3Raw(probePath, New ArraySampleProvider(pulse, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1)), 192000)
            Dim decoded = DecodeMono(probePath).Samples
            Dim best = 0
            For i = 1 To decoded.Length - 1
                If Math.Abs(decoded(i)) > Math.Abs(decoded(best)) Then best = i
            Next
            latency = Math.Clamp(best - pos, 0, pos)
        Finally
            TryDelete(probePath)
        End Try
        SyncLock latencyCache
            latencyCache(sampleRate) = latency
        End SyncLock
        Return latency
    End Function

    Private Sub EncodeMp3Raw(path As String, provider As ISampleProvider, bitRate As Integer)
        Try
            MediaFoundationEncoder.EncodeToMp3(New SampleToWaveProvider16(provider), path, bitRate)
        Catch ex As InvalidOperationException When ex.Message.Contains("encoder")
            Throw New InvalidOperationException("Windows' MP3 encoder couldn't encode this file: " & ex.Message, ex)
        End Try
    End Sub

    ''' <summary>Final MP3 = original ID3v2 tag (titles, cover art) + new audio + original ID3v1 tag.</summary>
    Private Sub CopyTags(original As String, encoded As String, dst As String)
        Dim v2 As Byte() = Array.Empty(Of Byte)(), v1 As Byte() = Array.Empty(Of Byte)()
        Using f = File.OpenRead(original)
            Dim head(9) As Byte
            If f.Read(head, 0, 10) = 10 AndAlso head(0) = AscW("I"c) AndAlso head(1) = AscW("D"c) AndAlso head(2) = AscW("3"c) Then
                Dim size = (CInt(head(6) And &H7F) << 21) Or (CInt(head(7) And &H7F) << 14) Or
                           (CInt(head(8) And &H7F) << 7) Or CInt(head(9) And &H7F)
                Dim total = 10 + size + If((head(5) And &H10) <> 0, 10, 0)
                If total <= f.Length Then
                    ReDim v2(total - 1)
                    f.Position = 0
                    f.ReadExactly(v2, 0, total)
                End If
            End If
            If f.Length >= 128 Then
                Dim tail(127) As Byte
                f.Position = f.Length - 128
                f.ReadExactly(tail, 0, 128)
                If tail(0) = AscW("T"c) AndAlso tail(1) = AscW("A"c) AndAlso tail(2) = AscW("G"c) Then v1 = tail
            End If
        End Using
        Using outFile = File.Create(dst)
            outFile.Write(v2, 0, v2.Length)
            Using enc = File.OpenRead(encoded)
                enc.CopyTo(outFile)
            End Using
            outFile.Write(v1, 0, v1.Length)
        End Using
    End Sub

    ' ------------------------------------------------------------ listening test (temp files)

    Public ReadOnly TempFolder As String = Path.Combine(Path.GetTempPath(), "mp3_tuner")

    ''' <summary>Render a clip of the song, original and shifted, to temp WAVs for A/B listening.</summary>
    Public Function RenderABClip(src As String, info As AudioInfo, startSec As Double, lengthSec As Double,
                                 settings As ShiftSettings) As (Original As String, Shifted As String)
        Dim clip As Single(), fmt As WaveFormat
        Using r = OpenReader(src)
            r.CurrentTime = TimeSpan.FromSeconds(Math.Max(0, startSec))
            fmt = r.WaveFormat
            Dim want = CInt(lengthSec * fmt.SampleRate) * fmt.Channels
            clip = New Single(want - 1) {}
            Dim got = 0
            While got < want
                Dim n = r.Read(clip, got, want - got)
                If n = 0 Then Exit While
                got += n
            End While
            If got < want Then Array.Resize(clip, got)
        End Using
        Return RenderPair(clip, fmt, settings, "ab")
    End Function

    ''' <summary>A sung-note-like A4 tone, and the same tone run through the shift.</summary>
    Public Function RenderToneTest(settings As ShiftSettings, Optional seconds As Double = 6) As (Original As String, Shifted As String)
        Const rate = 44100
        Dim frames = CInt(seconds * rate)
        Dim tone(frames * 2 - 1) As Single
        For i = 0 To frames - 1
            Dim t = i / CDbl(rate)
            Dim v = 0.35 * Math.Sin(2 * Math.PI * 440 * t) + 0.12 * Math.Sin(2 * Math.PI * 880 * t) +
                    0.06 * Math.Sin(2 * Math.PI * 1320 * t)
            v *= Math.Min(1, t / 0.05) * Math.Min(1, (seconds - t) / 0.05)   ' soft start/end
            tone(2 * i) = CSng(v)
            tone(2 * i + 1) = CSng(v)
        Next
        Return RenderPair(tone, WaveFormat.CreateIeeeFloatWaveFormat(rate, 2), settings, "tone")
    End Function

    Private Function RenderPair(samples As Single(), fmt As WaveFormat, settings As ShiftSettings, name As String) As (Original As String, Shifted As String)
        Directory.CreateDirectory(TempFolder)
        Dim id = Guid.NewGuid().ToString("N").Substring(0, 8)
        Dim a = Path.Combine(TempFolder, $"{name}_{id}_A.wav")
        Dim b = Path.Combine(TempFolder, $"{name}_{id}_B.wav")
        Dim frames = samples.Length \ fmt.Channels
        Dim floatInfo As New AudioInfo With {.IsFloat = True}
        WriteWav(a, New ArraySampleProvider(samples, fmt), floatInfo)
        Dim chain = BuildChain(Function() New ArraySampleProvider(samples, fmt), frames, settings.Cents, settings.Mode,
                               settings.PreserveFormants, Nothing, CancellationToken.None)
        Try
            WriteWav(b, chain.Provider, floatInfo)
        Finally
            For Each d In chain.Disposables
                d.Dispose()
            Next
        End Try
        Return (a, b)
    End Function

    Public Sub CleanTempFolder()
        Try
            If Directory.Exists(TempFolder) Then Directory.Delete(TempFolder, recursive:=True)
        Catch ex As IOException
        Catch ex As UnauthorizedAccessException
        End Try
    End Sub

    ' ------------------------------------------------------------ waveform / analysis

    ''' <summary>Decode a song to mono float samples at its own sample rate.</summary>
    Public Function DecodeMono(path As String) As (Samples As Single(), SampleRate As Integer)
        Using r = OpenReader(path)
            Dim ch = r.WaveFormat.Channels
            Dim result As New List(Of Single)(CInt(Math.Min(Integer.MaxValue, r.Length \ (4 * ch))))
            Dim buf(ChunkFrames * ch - 1) As Single
            Do
                Dim n = r.Read(buf, 0, buf.Length)
                If n = 0 Then Exit Do
                For i = 0 To n - ch Step ch
                    Dim sum = 0.0F
                    For c = 0 To ch - 1
                        sum += buf(i + c)
                    Next
                    result.Add(sum / ch)
                Next
            Loop
            Return (result.ToArray(), r.WaveFormat.SampleRate)
        End Using
    End Function

    ''' <summary>Min/max pairs for drawing a waveform: result(2*i) = min, result(2*i+1) = max.</summary>
    Public Function ReadPeaks(path As String, bins As Integer) As (Peaks As Single(), Duration As Double)
        Dim peaks(bins * 2 - 1) As Single
        Using r = OpenReader(path)
            Dim ch = r.WaveFormat.Channels
            Dim total = Math.Max(1L, r.Length \ (4L * ch))
            Dim buf(ChunkFrames * ch - 1) As Single
            Dim frame = 0L
            Do
                Dim n = r.Read(buf, 0, buf.Length)
                If n = 0 Then Exit Do
                For i = 0 To n - ch Step ch
                    Dim sum = 0.0F
                    For c = 0 To ch - 1
                        sum += buf(i + c)
                    Next
                    Dim v = sum / ch
                    Dim b = CInt(Math.Min(bins - 1, frame * bins \ total))
                    If v < peaks(2 * b) Then peaks(2 * b) = v
                    If v > peaks(2 * b + 1) Then peaks(2 * b + 1) = v
                    frame += 1
                Next
            Loop
            Return (peaks, frame / CDbl(r.WaveFormat.SampleRate))
        End Using
    End Function

    Private Sub TryDelete(path As String)
        Try
            If File.Exists(path) Then File.Delete(path)
        Catch ex As IOException
        Catch ex As UnauthorizedAccessException
        End Try
    End Sub

End Module

' ================================================================ sample providers

''' <summary>
''' Offline Rubber Band pitch shift. Reads the song once to "study" it, then again to shift it,
''' which gives the best quality and output that lines up exactly with the original.
''' </summary>
Friend Class PitchShiftProvider
    Implements ISampleProvider, IDisposable

    Private Const Chunk = 8192
    Private ReadOnly fmt As WaveFormat
    Private ReadOnly source As ISampleProvider
    Private ReadOnly stretcher As RubberBandStretcher
    Private ReadOnly cancel As CancellationToken
    Private ReadOnly inPlanes As Single()(), outPlanes As Single()()
    Private ReadOnly interleaved As Single()
    Private queue As Single() = Array.Empty(Of Single)()
    Private queueStart, queueCount As Integer
    Private inputDone, finished As Boolean

    ''' <summary>Exact length of the song in frames, counted during the study pass.</summary>
    Public ReadOnly Property SourceFrames As Long

    Public Sub New(openSource As Func(Of ISampleProvider), pitchScale As Double,
                   preserveFormants As Boolean, cancel As CancellationToken)
        Me.cancel = cancel
        Dim studySource = openSource()
        fmt = studySource.WaveFormat
        Dim ch = fmt.Channels
        ' R2 ("faster") engine with mixed transients: measured to hold notes within ~0.04 cents.
        ' (The R3 "finer" engine drifted 2-6 cents on notes with drum hits, so it isn't used.)
        Dim options = ProcessOffline Or TransientsMixed Or ChannelsTogether Or If(preserveFormants, FormantPreserved, 0)
        stretcher = New RubberBandStretcher(fmt.SampleRate, ch, options, pitchScale, Chunk)
        inPlanes = Enumerable.Range(0, ch).Select(Function(c) New Single(Chunk - 1) {}).ToArray()
        outPlanes = Enumerable.Range(0, ch).Select(Function(c) New Single(Chunk - 1) {}).ToArray()
        interleaved = New Single(Chunk * ch - 1) {}
        Try
            ' Pass 1: study the whole song.
            Do
                cancel.ThrowIfCancellationRequested()
                Dim n = ReadChunk(studySource)
                _SourceFrames += n
                stretcher.Study(inPlanes, n, final:=n = 0)
                If n = 0 Then Exit Do
            Loop
        Finally
            TryCast(studySource, IDisposable)?.Dispose()
        End Try
        ' Pass 2 reads from a fresh copy of the song.
        source = openSource()
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return fmt
        End Get
    End Property

    ''' <summary>Read up to Chunk frames and split them into one array per channel.</summary>
    Private Function ReadChunk(src As ISampleProvider) As Integer
        Dim ch = fmt.Channels
        Dim got = 0
        While got < interleaved.Length
            Dim n = src.Read(interleaved, got, interleaved.Length - got)
            If n = 0 Then Exit While
            got += n
        End While
        Dim frames = got \ ch
        For i = 0 To frames - 1
            For c = 0 To ch - 1
                inPlanes(c)(i) = interleaved(i * ch + c)
            Next
        Next
        Return frames
    End Function

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        Dim ch = fmt.Channels
        count -= count Mod ch
        While queueCount < count AndAlso Not finished
            cancel.ThrowIfCancellationRequested()
            Dim avail = stretcher.Available()
            If avail > 0 Then
                Dim n = stretcher.Retrieve(outPlanes, Math.Min(avail, Chunk))
                Enqueue(n)
            ElseIf avail < 0 OrElse inputDone Then
                finished = True
            Else
                Dim n = ReadChunk(source)
                If n = 0 Then inputDone = True
                stretcher.Process(inPlanes, n, final:=n = 0)
            End If
        End While
        Dim take = Math.Min(count, queueCount)
        For i = 0 To take - 1        ' plain loop: buffer may be a WaveBuffer byte array viewed as floats
            buffer(offset + i) = queue(queueStart + i)
        Next
        queueStart += take
        queueCount -= take
        Return take
    End Function

    Private Sub Enqueue(frames As Integer)
        Dim ch = fmt.Channels
        Dim needed = queueCount + frames * ch
        If queueStart + needed > queue.Length Then
            Dim bigger(Math.Max(needed * 2, 65536) - 1) As Single
            Array.Copy(queue, queueStart, bigger, 0, queueCount)
            queue = bigger
            queueStart = 0
        End If
        Dim w = queueStart + queueCount
        For i = 0 To frames - 1
            For c = 0 To ch - 1
                queue(w + i * ch + c) = outPlanes(c)(i)
            Next
        Next
        queueCount += frames * ch
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        stretcher.Dispose()
        TryCast(source, IDisposable)?.Dispose()
    End Sub

End Class

''' <summary>Reports the same samples at a different sample rate (tape-style speed change).</summary>
Friend Class RelabelledRateProvider
    Implements ISampleProvider

    Private ReadOnly source As ISampleProvider
    Private ReadOnly fmt As WaveFormat

    Public Sub New(source As ISampleProvider, ratio As Double)
        Me.source = source
        fmt = WaveFormat.CreateIeeeFloatWaveFormat(CInt(Math.Round(source.WaveFormat.SampleRate * ratio)),
                                                   source.WaveFormat.Channels)
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return fmt
        End Get
    End Property

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        Return source.Read(buffer, offset, count)
    End Function
End Class

''' <summary>Pads with silence or cuts so the output is exactly the expected number of frames.</summary>
Friend Class ExactLengthProvider
    Implements ISampleProvider

    Private ReadOnly source As ISampleProvider
    Private remaining As Long
    Private sourceDone As Boolean

    Public Sub New(source As ISampleProvider, frames As Long)
        Me.source = source
        remaining = frames * source.WaveFormat.Channels
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return source.WaveFormat
        End Get
    End Property

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        Dim want = CInt(Math.Min(count, remaining))
        If want <= 0 Then Return 0
        Dim got = 0
        While got < want AndAlso Not sourceDone
            Dim n = source.Read(buffer, offset + got, want - got)
            If n = 0 Then sourceDone = True
            got += n
        End While
        For i = got To want - 1
            buffer(offset + i) = 0.0F
        Next
        remaining -= want
        Return want
    End Function
End Class

''' <summary>Counts samples going to the writer for the progress bar, and stops on Cancel.</summary>
Friend Class ProgressProvider
    Implements ISampleProvider

    Private ReadOnly source As ISampleProvider
    Private ReadOnly total As Long
    Private ReadOnly progress As Action(Of Double)
    Private ReadOnly cancel As CancellationToken
    Private done As Long
    Private lastReport As Double = -1

    Public Sub New(source As ISampleProvider, frames As Long, progress As Action(Of Double), cancel As CancellationToken)
        Me.source = source
        total = Math.Max(1, frames * source.WaveFormat.Channels)
        Me.progress = progress
        Me.cancel = cancel
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return source.WaveFormat
        End Get
    End Property

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        cancel.ThrowIfCancellationRequested()
        Dim n = source.Read(buffer, offset, count)
        done += n
        Dim f = Math.Min(1.0, done / CDbl(total))
        If progress IsNot Nothing AndAlso f - lastReport >= 0.005 Then
            lastReport = f
            progress(f)
        End If
        Return n
    End Function
End Class

''' <summary>Plays back an in-memory interleaved float array.</summary>
Friend Class ArraySampleProvider
    Implements ISampleProvider

    Private ReadOnly samples As Single()
    Private ReadOnly fmt As WaveFormat
    Private position As Integer

    Public Sub New(samples As Single(), fmt As WaveFormat)
        Me.samples = samples
        Me.fmt = WaveFormat.CreateIeeeFloatWaveFormat(fmt.SampleRate, fmt.Channels)
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return fmt
        End Get
    End Property

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        Dim n = Math.Min(count, samples.Length - position)
        For i = 0 To n - 1
            buffer(offset + i) = samples(position + i)
        Next
        position += n
        Return n
    End Function
End Class
