using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory |
    DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32)]

namespace Shruti.Transcription.CrispAsr;

// CrispASR v0.8.59 session API. Both Qwen sizes use the "qwen3" backend in the C API.
internal static class QwenNative
{
    private const string Library = "CrispAsrRuntime/crispasr.dll";

    [StructLayout(LayoutKind.Sequential, Size = 48)]
    internal struct OpenParameters
    {
        internal int Version;
        internal int Threads;
        internal int UseGpu;
        internal int Verbosity;
        // ABI v1 reserves eight more zeroed ints.
    }

    [DllImport(Library, EntryPoint = "crispasr_session_open_with_params")]
    internal static extern ModelHandle Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string backend, in OpenParameters parameters);

    [DllImport(Library, EntryPoint = "crispasr_session_close")]
    private static extern void Close(IntPtr model);

    [DllImport(Library, EntryPoint = "crispasr_session_stream_kind")]
    internal static extern int StreamKind(ModelHandle model);

    [DllImport(Library, EntryPoint = "crispasr_session_stream_open")]
    internal static extern StreamHandle Begin(ModelHandle model, int threads, int stepMs, int lengthMs, int keepMs,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string language, int translate);

    [DllImport(Library, EntryPoint = "crispasr_stream_feed")]
    internal static extern int Feed(StreamHandle stream, float[] samples, int count);

    [DllImport(Library, EntryPoint = "crispasr_stream_flush")]
    internal static extern int Flush(StreamHandle stream);

    [DllImport(Library, EntryPoint = "crispasr_stream_get_text")]
    internal static extern int Read(StreamHandle stream, [Out] byte[] text, int capacity,
        IntPtr start, IntPtr end, IntPtr counter);

    [DllImport(Library, EntryPoint = "crispasr_stream_close")]
    private static extern void End(IntPtr stream);

    [DllImport(Library, EntryPoint = "crispasr_session_set_hotwords")]
    internal static extern int SetHints(ModelHandle model, [MarshalAs(UnmanagedType.LPUTF8Str)] string hints, float boost);

    [DllImport(Library, EntryPoint = "crispasr_session_transcribe_lang")]
    internal static extern ResultHandle Transcribe(ModelHandle model, float[] samples, int count,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string language);

    [DllImport(Library, EntryPoint = "crispasr_session_result_n_segments")]
    internal static extern int SegmentCount(ResultHandle result);

    [DllImport(Library, EntryPoint = "crispasr_session_result_segment_text")]
    internal static extern IntPtr SegmentText(ResultHandle result, int index);

    [DllImport(Library, EntryPoint = "crispasr_session_result_free")]
    private static extern void FreeResult(IntPtr result);

    internal sealed class ModelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ModelHandle() : base(true) { }
        protected override bool ReleaseHandle() { QwenNative.Close(handle); return true; }
    }

    internal sealed class StreamHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public StreamHandle() : base(true) { }
        protected override bool ReleaseHandle() { End(handle); return true; }
    }

    internal sealed class ResultHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ResultHandle() : base(true) { }
        protected override bool ReleaseHandle() { FreeResult(handle); return true; }
    }
}
