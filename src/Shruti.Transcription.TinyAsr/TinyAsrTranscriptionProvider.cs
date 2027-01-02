using System.Buffers.Binary;
using System.IO.Compression;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.TinyAsr;

public sealed class TinyAsrTranscriptionProvider : ITranscriptionProvider, IDisposable
{
    public const string ProviderId = "tinyasr";
    private readonly object _sync = new();
    private TinyAsrNative.ModelHandle? _model;
    private Bundle? _loaded;
    private bool _disposed;

    public string Id => ProviderId;
    public string DisplayName => "Telegram TinyASR";

    public Task<IReadOnlyList<EngineCapability>> ProbeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<EngineCapability>>(TinyAsrNative.IsAvailable()
            ? [new EngineCapability(Id, DisplayName, ComputeBackend.Cpu, "CPU",
                SupportsTimestamps: true, SupportsLanguageDetection: false, Warnings: [])]
            : []);
    }

    public Task<bool> CanRunModelAsync(TranscriptionModelDescriptor model, ComputeBackend requestedBackend,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        cancellationToken.ThrowIfCancellationRequested();
        if (model.ProviderId != Id || requestedBackend is not (ComputeBackend.Auto or ComputeBackend.Cpu)
            || !model.SupportedBackends.Contains(ComputeBackend.Cpu) || !TinyAsrNative.IsAvailable())
            return Task.FromResult(false);

        return Task.Run(() =>
        {
            try
            {
                lock (_sync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    GetModel(model.LocalPath);
                    return true;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return false;
            }
        }, cancellationToken);
    }

    public async Task<ITranscriptionSession> CreateSessionAsync(TranscriptionSessionOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Language != options.Model.LanguageHint ||
            !await CanRunModelAsync(options.Model, options.Backend, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("TinyASR needs its matching language pack, voice detector and CPU runtime.");

        return new TinyAsrSession(this, options);
    }

    internal async Task<TranscriptResult> RecognizeAsync(TranscriptionSessionOptions options,
        IAsyncEnumerable<ReadOnlyMemory<byte>> blocks, CancellationToken token)
    {
        // The decoder borrows the model until its native session is closed. Take
        // ownership out of the cache so a language switch cannot free it mid-stream.
        TinyAsrNative.ModelHandle model;
        Bundle? bundle;
        lock (_sync)
        {
            token.ThrowIfCancellationRequested();
            model = GetModel(options.Model.LocalPath);
            bundle = _loaded;
            _model = null;
        }

        try
        {
            var error = new byte[512];
            using TinyAsrNative.SessionHandle session = TinyAsrNative.NewSession(model, options.Language,
                IntPtr.Zero, 4, 0, error, (nuint)error.Length);
            if (session.IsInvalid) throw new InvalidOperationException(TinyAsrNative.ErrorMessage(error));
            return await TinyAsrSession.DecodeAsync(session, blocks, options.RecognitionHints, token).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (!_disposed && _model is null && _loaded == bundle) _model = model;
                else model.Dispose();
            }
        }
    }

    private TinyAsrNative.ModelHandle GetModel(string directory)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string speech = Path.Combine(directory, "model.tzf.gz");
        string vad = Path.Combine(directory, "silero_vad.onnx.gz");
        var bundle = new Bundle(directory, Stamp(speech), Stamp(vad));
        if (_loaded == bundle && _model is not null) return _model;

        byte[] pack = Decompress(speech, 64 * 1024 * 1024);
        byte[] detector = Decompress(vad, 4 * 1024 * 1024);
        var error = new byte[512];
        TinyAsrNative.ModelHandle model = TinyAsrNative.Load(pack, (nuint)pack.Length,
            detector, (nuint)detector.Length, error, (nuint)error.Length);
        if (model.IsInvalid) throw new InvalidDataException(TinyAsrNative.ErrorMessage(error));

        TinyAsrNative.SetThreads(model, (uint)Math.Min(4, Environment.ProcessorCount));
        _model?.Dispose();
        _model = model;
        _loaded = bundle;
        return model;
    }

    private static (long, DateTime) Stamp(string path)
    {
        var file = new FileInfo(path);
        return (file.Length, file.LastWriteTimeUtc);
    }

    private sealed record Bundle(string Directory, (long, DateTime) Speech, (long, DateTime) Detector);

    private static byte[] Decompress(string path, int limit)
    {
        // The pinned files are single-member gzip streams. Bound the size before allocating the native input.
        using FileStream file = File.OpenRead(path);
        if (file.Length < 18) throw new InvalidDataException("Incomplete TinyASR download.");
        file.Seek(-4, SeekOrigin.End);
        Span<byte> footer = stackalloc byte[4];
        file.ReadExactly(footer);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(footer);
        if (size == 0 || size > limit) throw new InvalidDataException("Unexpected TinyASR model size.");
        file.Position = 0;
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var data = new byte[size];
        gzip.ReadExactly(data);
        if (gzip.ReadByte() != -1) throw new InvalidDataException("Unexpected trailing TinyASR model data.");
        return data;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            _model?.Dispose();
            _model = null;
        }
    }
}
