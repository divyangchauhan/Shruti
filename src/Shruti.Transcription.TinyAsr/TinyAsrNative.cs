using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Shruti.Transcription.TinyAsr;

internal static class TinyAsrNative
{
    private const string Library = "tinyasr.dll";

    internal static bool IsAvailable()
    {
        try
        {
            return Version() == 10;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    [DllImport(Library, EntryPoint = "tinyasr_version")]
    private static extern uint Version();

    [DllImport(Library, EntryPoint = "tinyasr_load")]
    internal static extern ModelHandle Load(byte[] model, nuint modelLength, byte[] detector, nuint detectorLength,
        [Out] byte[] error, nuint errorLength);

    [DllImport(Library, EntryPoint = "tinyasr_set_threads")]
    internal static extern void SetThreads(ModelHandle model, uint threads);

    [DllImport(Library, EntryPoint = "tinyasr_free")]
    private static extern void Free(IntPtr model);

    [DllImport(Library, EntryPoint = "tinyasr_session_new")]
    internal static extern SessionHandle NewSession(ModelHandle model, [MarshalAs(UnmanagedType.LPUTF8Str)] string language,
        IntPtr clock, uint beam, int lowCpu, [Out] byte[] error, nuint errorLength);

    [DllImport(Library, EntryPoint = "tinyasr_session_set_context")]
    internal static extern void SetContext(SessionHandle session, [MarshalAs(UnmanagedType.LPUTF8Str)] string terms,
        IntPtr description, IntPtr caption, float score);

    [DllImport(Library, EntryPoint = "tinyasr_session_push")]
    private static extern IntPtr SessionPush(SessionHandle session, float[] samples, nuint count);

    [DllImport(Library, EntryPoint = "tinyasr_session_finish")]
    private static extern IntPtr SessionFinish(SessionHandle session);

    [DllImport(Library, EntryPoint = "tinyasr_session_free")]
    private static extern void FreeSession(IntPtr session);

    internal static string Push(SessionHandle session, float[] samples) =>
        ReadEvents(SessionPush(session, samples, (nuint)samples.Length));

    internal static string Finish(SessionHandle session) => ReadEvents(SessionFinish(session));

    private static string ReadEvents(IntPtr events) =>
        Marshal.PtrToStringUTF8(events) ?? throw new InvalidDataException("TinyASR returned no events.");

    internal static string ErrorMessage(byte[] error) => Encoding.UTF8.GetString(error).TrimEnd('\0');

    internal sealed class ModelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ModelHandle() : base(true) { }

        protected override bool ReleaseHandle()
        {
            Free(handle);
            return true;
        }
    }

    internal sealed class SessionHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SessionHandle() : base(true) { }

        protected override bool ReleaseHandle()
        {
            FreeSession(handle);
            return true;
        }
    }
}
