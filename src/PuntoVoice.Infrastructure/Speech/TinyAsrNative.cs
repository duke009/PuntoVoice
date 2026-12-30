using System.Runtime.InteropServices;

namespace PuntoVoice.Infrastructure.Speech;

internal static class TinyAsrNative
{
    public const int ErrSize = 1024;
    private const string Dll = "tinyasr";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint tinyasr_version();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_load_file(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string asrPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string vadPath,
        IntPtr err,
        nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int tinyasr_set_para_file(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string paraPath,
        IntPtr err,
        nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_free(IntPtr models);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint tinyasr_chunk_ms(IntPtr models);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint tinyasr_lang_count(IntPtr models);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_lang(IntPtr models, uint index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_set_threads(IntPtr models, uint threads);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_session_new(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string lang,
        IntPtr clock,
        uint beam,
        int lowCpu,
        IntPtr err,
        nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_session_push(IntPtr session, float[] pcm, nuint n);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_session_finish(IntPtr session);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_session_free(IntPtr session);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_file_new(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string lang,
        uint beam,
        IntPtr err,
        nuint errLen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_file_push(IntPtr file, float[] pcm, nuint n);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_file_finish(IntPtr file);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr tinyasr_file_next(IntPtr file);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void tinyasr_file_free(IntPtr file);

    public static IntPtr AllocateErrorBuffer()
    {
        IntPtr buffer = Marshal.AllocHGlobal(ErrSize);
        Marshal.WriteByte(buffer, 0, 0);
        return buffer;
    }

    public static string ReadError(IntPtr buffer)
    {
        if (buffer == IntPtr.Zero)
        {
            return string.Empty;
        }

        string? value = Marshal.PtrToStringUTF8(buffer);
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }
}
