using Shruti.Transcription.Abstractions;

namespace Shruti.Models;

public static class RecommendedModelCatalog
{
    public static ModelCatalog Create()
    {
        return new ModelCatalog(
            SchemaVersion: 1,
            Revision: "whisper-cpp-openvino-crispasr-tinyasr-2026.12",
            Models:
            [
                CreateWhisperModel(
                    "whisper-tiny-en",
                    "Whisper tiny.en",
                    "ggml-tiny.en.bin",
                    77_704_715,
                    "c78c86eb1a8faa21b369bcd33207cc90d64ae9df"),
                CreateWhisperModel(
                    "whisper-base-en",
                    "Whisper base.en",
                    "ggml-base.en.bin",
                    147_964_211,
                    "137c40403d78fd54d454da0f9bd998f78703390c"),
                CreateWhisperModel(
                    "whisper-small-en",
                    "Whisper small.en",
                    "ggml-small.en.bin",
                    487_614_201,
                    "db8a495a91d927739e50b3fc1cc4c6b8f6c2d022"),
                CreateMultilingualWhisperTurboModel(
                    "whisper-large-v3-turbo-q5",
                    "Whisper large-v3-turbo Q5 (Multilingual)",
                    "ggml-large-v3-turbo-q5_0.bin",
                    574_041_195,
                    "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2"),
                CreateMultilingualWhisperTurboModel(
                    "whisper-large-v3-turbo-q8",
                    "Whisper large-v3-turbo Q8 (Multilingual)",
                    "ggml-large-v3-turbo-q8_0.bin",
                    874_188_075,
                    "317eb69c11673c9de1e1f0d459b253999804ec71ac4c23c17ecf5fbe24e259a1"),
                CreateCrispAsrModel(
                    "qwen3-asr-0.6b-q8",
                    "Qwen3-ASR 0.6B Q8",
                    "qwen3-asr-0.6b-q8_0.gguf",
                    "cstr/qwen3-asr-0.6b-GGUF",
                    1_006_809_760,
                    "f547589d5ca582e093b2d3312ad9ff13b609b43d413f972c0e92b823dde70a00",
                    isRecommended: false),
                CreateCrispAsrModel(
                    "qwen3-asr-1.7b-q4k",
                    "Qwen3-ASR 1.7B Q4_K",
                    "qwen3-asr-1.7b-q4_k-imatrix.gguf",
                    "cstr/qwen3-asr-1.7b-GGUF",
                    1_607_208_832,
                    "361c9881dd8eaead03b4560798f91f69b3500694350a0f2ee6283026d21fb2a0",
                    isRecommended: true),
                CreateCrispAsrModel(
                    "cohere-transcribe-2-nano-q8",
                    "Cohere Transcribe 2 Nano (450M) Q8",
                    "cohere-transcribe-2-nano-q8_0.gguf",
                    "cstr/cohere-transcribe-2.0-nano-GGUF",
                    504_498_240,
                    "190d17c4cc5eb57cea55d4b8dae41ec1c033c6f7e8a7bd1efcd526d0cc4e9037",
                    isRecommended: false),
                CreateCrispAsrModel(
                    "cohere-transcribe-2-q8",
                    "Cohere Transcribe 2 (2B) Q8",
                    "cohere-transcribe-2-q8_0.gguf",
                    "cstr/cohere-transcribe-2.0-GGUF",
                    2_313_732_064,
                    "4f9e7fa9b5af1f4f993d6984f2218ffa38502a8578dc821f99aecefbea561820",
                    isRecommended: false),
                CreateCrispAsrModel(
                    "granite-speech-4.1-2b-q4k",
                    "IBM Granite Speech 4.1 (2B) Q4_K",
                    "granite-speech-4.1-2b-q4_k-f16enc.gguf",
                    "cstr/granite-speech-4.1-2b-GGUF",
                    2_268_201_440,
                    "077f5afeb5519c7b73aee163be422ecfa934fa56e16804d970630b44cc4c32cf",
                    isRecommended: false),
                CreateOpenVinoWhisperBaseModel(),
                CreateTinyAsrModel("en", "English", "en-ru-uk", 33_400_935,
                    "5215d4e6c90b9c119f1267862d83833ba5b6ea9c28c5df4ebefe4265e26f2f53"),
                CreateTinyAsrModel("hi", "Hindi", "hi-mr-ur", 31_845_582,
                    "e3e961db0dfb0fc7508b70015280a1e7aae97d5a458840ca08b7d475e59a94ed"),
                CreateTinyAsrModel("gu", "Gujarati", "gu-bn-pa-si-or-as", 38_290_793,
                    "5199fb8981ed019731d7baa1b078043607814b9c10ee76f0ef741a4583d9c83d")
            ]);
    }

    private static ModelCatalogEntry CreateWhisperModel(
        string id,
        string displayName,
        string fileName,
        long sizeBytes,
        string sha1)
    {
        return new ModelCatalogEntry(
            id,
            displayName,
            ProviderId: "whisper.cpp",
            LocalFileName: fileName,
            ModelFileFormat.Ggml,
            LanguageHint: "en",
            sizeBytes,
            new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{fileName}"),
            new ModelIntegrity(ModelHashAlgorithm.Sha1, sha1),
            [ComputeBackend.Cpu, ComputeBackend.Gpu],
            IsRecommended: true);
    }

    private static ModelCatalogEntry CreateMultilingualWhisperTurboModel(
        string id,
        string displayName,
        string fileName,
        long sizeBytes,
        string sha256)
    {
        return new ModelCatalogEntry(
            id,
            displayName,
            ProviderId: "whisper.cpp",
            LocalFileName: fileName,
            ModelFileFormat.Ggml,
            LanguageHint: "en",
            sizeBytes,
            new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{fileName}"),
            new ModelIntegrity(ModelHashAlgorithm.Sha256, sha256),
            [ComputeBackend.Cpu, ComputeBackend.Gpu],
            IsRecommended: true);
    }

    private static ModelCatalogEntry CreateCrispAsrModel(
        string id,
        string displayName,
        string fileName,
        string repository,
        long sizeBytes,
        string sha256,
        bool isRecommended)
    {
        return new ModelCatalogEntry(
            id,
            displayName,
            ProviderId: "crispasr",
            LocalFileName: fileName,
            ModelFileFormat.Gguf,
            LanguageHint: "en",
            sizeBytes,
            new Uri($"https://huggingface.co/{repository}/resolve/main/{fileName}"),
            new ModelIntegrity(ModelHashAlgorithm.Sha256, sha256),
            [ComputeBackend.Gpu, ComputeBackend.Cpu],
            IsRecommended: isRecommended);
    }

    private static ModelCatalogEntry CreateTinyAsrModel(
        string language, string name, string pack, long size, string sha256)
    {
        const string repository = "https://huggingface.co/TelegramMessenger/TinyASR/resolve/0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239/models";
        ModelArtifact speech = Artifact(repository, $"{pack}.tzf.gz", size, sha256);
        ModelArtifact detector = Artifact(repository, "silero_vad.onnx.gz", 1_936_861,
            "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13");
        return new ModelCatalogEntry(
            $"tinyasr-{language}", $"TinyASR {name}", "tinyasr", $"tinyasr-{language}",
            ModelFileFormat.TinyAsr, language, speech.SizeBytes + detector.SizeBytes,
            DownloadUri: null, Integrity: null, [ComputeBackend.Cpu],
            IsRecommended: language == "en",
            Artifacts: [speech with { RelativePath = "model.tzf.gz" }, detector]);
    }

    private static ModelCatalogEntry CreateOpenVinoWhisperBaseModel()
    {
        const string repository = "https://huggingface.co/OpenVINO/whisper-base-int8-ov/resolve/main";
        return new ModelCatalogEntry(
            "openvino-whisper-base-int8",
            "Whisper base INT8",
            ProviderId: "openvino-genai",
            LocalFileName: "whisper-base-int8-ov",
            ModelFileFormat.OpenVinoIr,
            LanguageHint: "en",
            SizeBytes: 84_707_540,
            DownloadUri: null,
            Integrity: null,
            [ComputeBackend.Npu, ComputeBackend.Gpu, ComputeBackend.Cpu],
            IsRecommended: true,
            Artifacts:
            [
                Artifact(repository, "added_tokens.json", 34_604, "9715fd2243b6f06a5858b5e32950d2853f73dd5bc201aafcf76f5082a2d8acd1"),
                Artifact(repository, "config.json", 1_320, "7580357cd33e60d3c453b90b6ab4d78606cbc5de32cc2da8df873468dcfac237"),
                Artifact(repository, "generation_config.json", 3_802, "a24ccb25a8638fb23d3acfa0b234982497dd30bb3c577d145619525629f38e97"),
                Artifact(repository, "merges.txt", 493_869, "2df2990a395e35e8dfbc7511e08c12d56018d8d04691e0133e5d63b21e154dc6"),
                Artifact(repository, "normalizer.json", 52_666, "bf1c507dc8724ca9cf9903640dacfb69dae2f00edee4f21ceba106a7392f26dd"),
                Artifact(repository, "openvino_config.json", 443, "62a8f3b61e52493b7b60ca1b2f42bd1aa34e2c95df4230945507d45537cafd5e"),
                Artifact(repository, "openvino_decoder_model.bin", 52_439_987, "1e373d629c4a1a5c7a1964188f77c2b52b0bb488f27015fd9dc35bcb1e7eef42"),
                Artifact(repository, "openvino_decoder_model.xml", 564_428, "901c8584bd9c7721b879d617d2941fb9c318150cfec5d04056bc8faaa9745285"),
                Artifact(repository, "openvino_detokenizer.bin", 736_181, "2542d1fe6c4c5d838e7b7c61b24996b94ae0cb54e64ff6dbaab2b9dd5ddd7ca0"),
                Artifact(repository, "openvino_detokenizer.xml", 9_699, "2ef46e0d325a858753784b4f96172bd0e627cd9ff1fd0c9db5ac8bc1785b8c7f"),
                Artifact(repository, "openvino_encoder_model.bin", 23_097_456, "a0aa4518850411dfadc7799b426d7c08e966a85367be96588432fbadf40789d8"),
                Artifact(repository, "openvino_encoder_model.xml", 295_834, "79dc09241718475ca14277bb16766cfb688b279f412cae8972b1c1857863ae3a"),
                Artifact(repository, "openvino_tokenizer.bin", 1_898_933, "846f3c65f7a71f120fce7aaaf41b342f0767eb13e3c4e7c2a54f1d49b5c38fda"),
                Artifact(repository, "openvino_tokenizer.xml", 27_011, "3e4ddd6e2031c307d5db367630298ae77d6f9f5675b689cb536e0da617a0e38d"),
                Artifact(repository, "preprocessor_config.json", 356, "994838f1fa6462c8b9b3c90edada831f11f3dd8b4664634e18f4694d005c9dbf"),
                Artifact(repository, "special_tokens_map.json", 2_194, "e67ae3a0aaa99abcd9f187138e12db1f65c16a14761c50ef10eef2c174a7a691"),
                Artifact(repository, "tokenizer.json", 3_930_494, "7b469ff15eb7816315aa45eec391f5943d639b9d73d110f5c003df5192fd54e3"),
                Artifact(repository, "tokenizer_config.json", 282_713, "21a4fc0483c14b87f4e0bbc177a9a357479bfa7c95aaf21ad53d71e9c5afafb9"),
                Artifact(repository, "vocab.json", 835_550, "8f680bba319e01a653d2e8a5dbc17a9157179e0576e6ce74ce0c06356c6e24f9")
            ]);
    }

    private static ModelArtifact Artifact(string repository, string relativePath, long sizeBytes, string sha256)
    {
        return new ModelArtifact(
            relativePath,
            new Uri($"{repository}/{relativePath}?download=true"),
            sizeBytes,
            new ModelIntegrity(ModelHashAlgorithm.Sha256, sha256));
    }
}
