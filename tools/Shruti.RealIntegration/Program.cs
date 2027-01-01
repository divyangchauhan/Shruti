using System.Diagnostics;
using Shruti.Transcription.CrispAsr;
using Shruti.Models;
using Shruti.Storage;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.WhisperCpp;
using Shruti.Transcription.OpenVino;
using Shruti.Transcription.TinyAsr;

const string jfkAudioUrl = "https://raw.githubusercontent.com/ggml-org/whisper.cpp/5ed76e9a079962f1c85cfce44edd325c27ef1f97/samples/jfk.wav";
bool useNpu = args.Contains("--npu", StringComparer.OrdinalIgnoreCase);
bool useGpu = args.Contains("--gpu", StringComparer.OrdinalIgnoreCase);
if (useNpu && useGpu)
{
    throw new ArgumentException("Choose either --gpu or --npu.");
}

var paths = AppDataPaths.CreateDefault();
paths.EnsureCreated();

using var httpClient = new HttpClient();
var modelManager = new ModelManager(
    paths.ModelsDirectory,
    new HttpModelDownloadClient(httpClient),
    new ModelIntegrityVerifier());
ModelCatalogEntry modelEntry = RecommendedModelCatalog.Create().GetRequiredModel(
    ReadOption(args, "--model") ?? (useNpu ? "openvino-whisper-base-int8" : "whisper-tiny-en"));
string? audioPath = ReadOption(args, "--audio");
string? expected = ReadOption(args, "--expect");
bool silence = args.Contains("--silence", StringComparer.OrdinalIgnoreCase);
if ((audioPath is null) != (expected is null) || (silence && audioPath is not null) ||
    (!silence && modelEntry.LanguageHint != "en" && audioPath is null))
    throw new ArgumentException("For a custom speech fixture provide --audio <wav> and --expect <phrase>.");
var progress = new ModelDownloadProgressReporter();

ModelInstallResult install = await modelManager.DownloadAsync(modelEntry, progress, CancellationToken.None);
Console.WriteLine();
if (!install.Succeeded || install.Model is null)
{
    throw new InvalidOperationException(install.Message ?? "The verified transcription model could not be installed.");
}

string fixtureDirectory = Path.Combine(paths.RootPath, "Integration");
string fixturePath = audioPath ?? Path.Combine(fixtureDirectory, "jfk.wav");
Directory.CreateDirectory(fixtureDirectory);
if (!silence && audioPath is null && !File.Exists(fixturePath))
{
    Console.WriteLine("Downloading pinned speech fixture...");
    byte[] audio = await httpClient.GetByteArrayAsync(jfkAudioUrl);
    await File.WriteAllBytesAsync(fixturePath, audio);
}

byte[] pcmAudio = silence ? new byte[16_000 * sizeof(short) * 3] : ReadPcm16Mono16KhzWave(fixturePath);
using var tinyAsr = new TinyAsrTranscriptionProvider();
var detector = new WhisperCppSpeechActivityDetector(
    Path.Combine(AppContext.BaseDirectory, "SpeechDetection", "ggml-silero-v6.2.0.bin"));
await using var crispAsr = new CrispAsrTranscriptionProvider(speechDetector: detector);
await using var openVino = new OpenVinoTranscriptionProvider(detector);
await using var whisper = new WhisperCppTranscriptionProvider(
    new WhisperCppTranscriptionEngine(new WhisperCppNativeApi()), detector);
ITranscriptionProvider provider = modelEntry.ProviderId switch
{
    TinyAsrTranscriptionProvider.ProviderId => tinyAsr,
    CrispAsrTranscriptionProvider.ProviderId => crispAsr,
    "openvino-genai" => openVino,
    _ => whisper
};
var options = new TranscriptionSessionOptions(
    install.Model.ToTranscriptionModelDescriptor(),
    useNpu ? ComputeBackend.Npu : useGpu ? ComputeBackend.Gpu : ComputeBackend.Cpu,
    modelEntry.LanguageHint,
    TranscriptionMode.Balanced,
    RecognitionHints: ReadOption(args, "--hint") is string hint ? new RecognitionHints([hint], hint) : null);
IReadOnlyList<EngineCapability> capabilities = await provider.ProbeAsync(CancellationToken.None);
Console.WriteLine($"Available devices: {string.Join(", ", capabilities.Select(capability => capability.Backend))}");
Console.WriteLine($"Requested backend: {options.Backend}");
if (!capabilities.Any(capability => capability.Backend == options.Backend))
{
    throw new InvalidOperationException($"The runtime does not expose {options.Backend}.");
}

await using ITranscriptionSession session = await provider.CreateSessionAsync(options, CancellationToken.None);
TranscriptResult result;
if (args.Contains("--stream"))
{
    if (session is not IStreamingTranscriptionSession live)
        throw new InvalidOperationException("Model does not support streaming.");
    var clock = Stopwatch.StartNew();
    result = await live.TranscribeStreamingAsync(PacedFrames(pcmAudio, clock), CancellationToken.None);
    Console.WriteLine($"Recognition after scheduled release: {clock.Elapsed.TotalMilliseconds - pcmAudio.Length / 32d:F0} ms");
}
else
{
    result = await session.TranscribeAsync(pcmAudio, CancellationToken.None);
}
Console.WriteLine(silence ? $"Silence result: '{result.Text}'" : result.Text);
if (silence ? !string.IsNullOrWhiteSpace(result.Text) : !result.Text.Contains(expected ?? "ask not", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Unexpected final transcript.");
if (provider == tinyAsr && !silence &&
    (result.Segments.Count == 0 || result.Segments.Any(word => word.Start < TimeSpan.Zero || word.End < word.Start)))
    throw new InvalidOperationException("Expected word timestamps for the TinyASR transcript.");

static async IAsyncEnumerable<ReadOnlyMemory<byte>> PacedFrames(byte[] audio, Stopwatch clock)
{
    // 50 ms deliberately crosses TinyASR's internal 32 ms block boundaries.
    for (int offset = 0; offset < audio.Length; offset += 1600)
    {
        int length = Math.Min(1600, audio.Length - offset);
        TimeSpan wait = TimeSpan.FromSeconds((offset + length) / 32000d) - clock.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);
        yield return audio.AsMemory(offset, length);
    }
}

static string? ReadOption(string[] arguments, string name)
{
    int index = Array.IndexOf(arguments, name);
    if (index < 0) return null;
    if (index + 1 >= arguments.Length || string.IsNullOrWhiteSpace(arguments[index + 1]) ||
        arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
        throw new ArgumentException($"{name} requires a value.");
    return arguments[index + 1];
}

static byte[] ReadPcm16Mono16KhzWave(string path)
{
    using var stream = File.OpenRead(path);
    using var reader = new BinaryReader(stream);

    if (ReadFourCc(reader) != "RIFF" || reader.ReadInt32() < 0 || ReadFourCc(reader) != "WAVE")
    {
        throw new InvalidOperationException("The speech fixture is not a RIFF/WAVE file.");
    }

    short audioFormat = 0;
    short channels = 0;
    int sampleRate = 0;
    short bitsPerSample = 0;
    byte[]? data = null;

    while (stream.Position < stream.Length)
    {
        string chunkId = ReadFourCc(reader);
        int chunkLength = reader.ReadInt32();
        if (chunkLength < 0 || stream.Position + chunkLength > stream.Length)
        {
            throw new InvalidOperationException("The speech fixture contains an invalid WAVE chunk.");
        }

        if (chunkId == "fmt ")
        {
            audioFormat = reader.ReadInt16();
            channels = reader.ReadInt16();
            sampleRate = reader.ReadInt32();
            reader.ReadInt32();
            reader.ReadInt16();
            bitsPerSample = reader.ReadInt16();
            stream.Position += chunkLength - 16;
        }
        else if (chunkId == "data")
        {
            data = reader.ReadBytes(chunkLength);
        }
        else
        {
            stream.Position += chunkLength;
        }

        if (chunkLength % 2 != 0)
        {
            stream.Position++;
        }
    }

    if (audioFormat != 1 || channels != 1 || sampleRate != 16_000 || bitsPerSample != 16 || data is null)
    {
        throw new InvalidOperationException("The speech fixture must be PCM16, mono, and sampled at 16 kHz.");
    }

    return data;
}

static string ReadFourCc(BinaryReader reader)
{
    return new string(reader.ReadChars(4));
}

sealed class ModelDownloadProgressReporter : IProgress<ModelDownloadProgress>
{
    private int _lastPercent = -1;

    public void Report(ModelDownloadProgress value)
    {
        if (value.Fraction is not double fraction)
        {
            return;
        }

        int percent = (int)Math.Floor(fraction * 100);
        if (percent == _lastPercent)
        {
            return;
        }

        _lastPercent = percent;
        Console.Write($"\rModel download: {percent}%");
    }
}
