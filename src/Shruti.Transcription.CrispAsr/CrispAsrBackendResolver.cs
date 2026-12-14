using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public sealed record CrispAsrBackendSpec(
    string? BackendName,
    bool UsesContextField,
    bool UsesHotwordsFlag);

public static class CrispAsrBackendResolver
{
    public static CrispAsrBackendSpec Resolve(TranscriptionModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        string id = model.Id.ToLowerInvariant();
        string fileName = Path.GetFileName(model.LocalPath).ToLowerInvariant();

        if (id.Contains("qwen3-asr-1.7b", StringComparison.Ordinal) ||
            fileName.Contains("qwen3-asr-1.7b", StringComparison.Ordinal))
        {
            return new CrispAsrBackendSpec("qwen3-1.7b", UsesContextField: true, UsesHotwordsFlag: false);
        }

        if (id.Contains("qwen3-asr", StringComparison.Ordinal) ||
            fileName.Contains("qwen3-asr", StringComparison.Ordinal))
        {
            return new CrispAsrBackendSpec("qwen3", UsesContextField: true, UsesHotwordsFlag: false);
        }

        if (id.Contains("cohere-transcribe-2", StringComparison.Ordinal) ||
            fileName.Contains("cohere-transcribe-2", StringComparison.Ordinal))
        {
            return new CrispAsrBackendSpec("cohere_v2", UsesContextField: false, UsesHotwordsFlag: false);
        }

        if (id.Contains("granite-speech-4.1", StringComparison.Ordinal) ||
            fileName.Contains("granite-speech-4.1", StringComparison.Ordinal))
        {
            bool isPlus = id.Contains("plus", StringComparison.Ordinal) ||
                fileName.Contains("plus", StringComparison.Ordinal);
            return new CrispAsrBackendSpec(
                isPlus ? "granite-4.1-plus" : "granite-4.1",
                UsesContextField: false,
                UsesHotwordsFlag: true);
        }

        return new CrispAsrBackendSpec(null, UsesContextField: false, UsesHotwordsFlag: false);
    }
}
