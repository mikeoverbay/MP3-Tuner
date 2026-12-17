// P/Invoke bridge to tunernative (native/tunernative.c): miniaudio + LAME + Rubber Band in one library.
// Windows: tunernative.dll, macOS: libtunernative.dylib, both next to the app.

using System.Runtime.InteropServices;

namespace Mp3Tuner.Core;

internal static unsafe class Native
{
    private const string Lib = "tunernative";

    // ---- decoding (miniaudio)
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tn_decoder_open(byte* utf8Path, out int channels, out int sampleRate, out long frames);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern long tn_decoder_read(IntPtr decoder, float* output, long frames);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tn_decoder_seek(IntPtr decoder, long frame);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tn_decoder_close(IntPtr decoder);

    // ---- MP3 encoding (LAME)
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tn_lame_version();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tn_mp3_open(byte* utf8Path, int sampleRate, int channels, int kbps);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tn_mp3_write(IntPtr encoder, float* interleaved, int frames);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tn_mp3_close(IntPtr encoder);

    // ---- output devices and playback (miniaudio)
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tn_device_count();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tn_device_name(int index, byte* buffer, int bufferLength);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tn_player_open(int deviceIndex, int sampleRate, int channels,
        delegate* unmanaged[Cdecl]<float*, uint, IntPtr, void> fill, IntPtr user);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tn_player_start(IntPtr player);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tn_player_close(IntPtr player);

    // ---- Rubber Band C API
    public const int ProcessOffline = 0x0;
    public const int TransientsMixed = 0x100;
    public const int FormantPreserved = 0x1000000;
    public const int ChannelsTogether = 0x10000000;

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr rubberband_new(uint sampleRate, uint channels, int options, double timeRatio, double pitchScale);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rubberband_delete(IntPtr state);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rubberband_get_engine_version(IntPtr state);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rubberband_set_max_process_size(IntPtr state, uint samples);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rubberband_study(IntPtr state, float** input, uint samples, int final);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rubberband_process(IntPtr state, float** input, uint samples, int final);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int rubberband_available(IntPtr state);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint rubberband_retrieve(IntPtr state, float** output, uint samples);

    /// <summary>Zero-terminated UTF-8 bytes for a path.</summary>
    public static byte[] Utf8(string s)
    {
        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(s) + 1];
        System.Text.Encoding.UTF8.GetBytes(s, 0, s.Length, bytes, 0);
        return bytes;
    }

    public static string LameVersion => Marshal.PtrToStringUTF8(tn_lame_version()) ?? "";
}
