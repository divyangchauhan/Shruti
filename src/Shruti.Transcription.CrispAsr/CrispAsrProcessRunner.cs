using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public sealed class CrispAsrProcessRunner : ICrispAsrProcessRunner
{
    private static readonly Regex VulkanDeviceRegex = new(
        @"ggml_vulkan:\s*0\s*=\s*(?<name>[^\r\n|]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CpuDeviceRegex = new(
        @"name=CPU\s+desc=(?<name>[^\r\n]+?)(?:\s+mem=|\r|\n|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ISpeechActivityDetector? _speechDetector;
    private readonly string? _configuredExecutablePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http = new(new HttpClientHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private volatile CrispAsrHardwareCapabilities? _cachedCapabilities;
    private Process? _process;
    private string? _activeModelPath;
    private ComputeBackend? _activeBackend;
    private string? _activeBackendName;
    private string? _activeApiKey;
    private Uri? _activeEndpoint;
    private readonly CancellationTokenSource _shutdown = new();
    private QwenDecoder? _qwen;
    private volatile bool _disposed;

    public CrispAsrProcessRunner(string? configuredExecutablePath = null, ISpeechActivityDetector? speechDetector = null)
    {
        _speechDetector = speechDetector;
        _configuredExecutablePath = configuredExecutablePath;
    }

    public async Task<CrispAsrHardwareCapabilities> ProbeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Readiness checks must not wait for the user to release the dictation key.
        if (_cachedCapabilities is { } cached) return cached;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cachedCapabilities is not null)
            {
                return _cachedCapabilities;
            }

            string? executablePath = CrispAsrRuntimePaths.ResolveExecutablePath(_configuredExecutablePath);
            if (executablePath is null)
            {
                return new CrispAsrHardwareCapabilities(false, false, false, string.Empty, string.Empty);
            }

            _cachedCapabilities = await RunDiagnosticsProbeAsync(executablePath, cancellationToken)
                .ConfigureAwait(false);
            return _cachedCapabilities;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TranscriptResult> TranscribeQwenAsync(TranscriptionSessionOptions options,
        IAsyncEnumerable<ReadOnlyMemory<byte>> frames, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // The CLI and C API each own a copy of the model. Keep only one resident.
            StopProcess();
            if (_qwen is not null && !_qwen.Matches(options))
            {
                _qwen.Dispose();
                _qwen = null;
            }
            _qwen ??= new QwenDecoder(options);
            return await _qwen.DecodeAsync(options, frames, _speechDetector, linked.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!linked.IsCancellationRequested)
        {
            _qwen?.Dispose();
            _qwen = null;
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PrepareAsync(TranscriptionModelDescriptor model, ComputeBackend backend, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PrepareServerAsync(model, backend, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CrispAsrBackendSpec> PrepareServerAsync(TranscriptionModelDescriptor model, ComputeBackend backend,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string executablePath = CrispAsrRuntimePaths.ResolveExecutablePath(_configuredExecutablePath)
            ?? throw new InvalidOperationException("The packaged CrispASR speech runtime is missing.");

        _qwen?.Dispose();
        _qwen = null;
        CrispAsrBackendSpec spec = CrispAsrBackendResolver.Resolve(model);
        await EnsureServerReadyAsync(executablePath, model.LocalPath, backend, spec, cancellationToken).ConfigureAwait(false);
        return spec;
    }

    public async Task<TranscriptResult> TranscribeAsync(
        CrispAsrTranscriptionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var backendSpec = await PrepareServerAsync(request.Model, request.Backend, cancellationToken).ConfigureAwait(false);
            string responseJson = await SendTranscriptionRequestAsync(request, backendSpec, cancellationToken)
                .ConfigureAwait(false);
            return CrispAsrResponseParser.Parse(responseJson, request.AudioDuration);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _qwen?.Dispose();
            _shutdown.Dispose();
            StopProcess();
            _http.Dispose();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    public static CrispAsrHardwareCapabilities ParseDiagnosticsOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return new CrispAsrHardwareCapabilities(true, false, true, string.Empty, "CrispASR CPU");
        }

        bool hasVulkanDevice = output.Contains("Vulkan (devices:", StringComparison.OrdinalIgnoreCase) &&
            !output.Contains("Vulkan (devices: 0)", StringComparison.OrdinalIgnoreCase);
        bool hasCpu = output.Contains("CPU (devices:", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("ggml backends", StringComparison.OrdinalIgnoreCase);

        Match gpuMatch = VulkanDeviceRegex.Match(output);
        string gpuName = gpuMatch.Success ? gpuMatch.Groups["name"].Value.Trim() : "CrispASR Vulkan GPU";

        Match cpuMatch = CpuDeviceRegex.Match(output);
        string cpuName = cpuMatch.Success ? cpuMatch.Groups["name"].Value.Trim() : "CrispASR CPU";

        return new CrispAsrHardwareCapabilities(
            IsAvailable: true,
            SupportsGpu: hasVulkanDevice,
            SupportsCpu: hasCpu,
            GpuDeviceName: hasVulkanDevice ? gpuName : string.Empty,
            CpuDeviceName: cpuName);
    }

    private static async Task<CrispAsrHardwareCapabilities> RunDiagnosticsProbeAsync(
        string executablePath,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!
        };
        start.ArgumentList.Add("--diagnostics");

        using var process = Process.Start(start);
        if (process is null)
        {
            return new CrispAsrHardwareCapabilities(false, false, false, string.Empty, string.Empty);
        }

        var outputBuilder = new StringBuilder();
        var errorBuilder = new StringBuilder();
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                lock (outputBuilder)
                {
                    outputBuilder.AppendLine(args.Data);
                }
            }
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                lock (errorBuilder)
                {
                    errorBuilder.AppendLine(args.Data);
                }
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            return new CrispAsrHardwareCapabilities(true, false, true, string.Empty, "CrispASR CPU");
        }

        string combined = outputBuilder.ToString() + Environment.NewLine + errorBuilder.ToString();
        return ParseDiagnosticsOutput(combined);
    }

    private async Task EnsureServerReadyAsync(
        string executablePath,
        string modelPath,
        ComputeBackend requestedBackend,
        CrispAsrBackendSpec backendSpec,
        CancellationToken cancellationToken)
    {
        string normalizedModelPath = Path.GetFullPath(modelPath);
        if (_process is { HasExited: false } &&
            string.Equals(_activeModelPath, normalizedModelPath, StringComparison.OrdinalIgnoreCase) &&
            _activeBackend == requestedBackend &&
            string.Equals(_activeBackendName, backendSpec.BackendName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!File.Exists(normalizedModelPath))
        {
            throw new FileNotFoundException("The selected CrispASR model file is missing.", normalizedModelPath);
        }

        StopProcess();

        bool tryGpu = requestedBackend is ComputeBackend.Gpu or ComputeBackend.Auto;
        if (tryGpu)
        {
            try
            {
                await StartServerAsync(
                        executablePath,
                        normalizedModelPath,
                        useCpu: false,
                        backendSpec,
                        cancellationToken)
                    .ConfigureAwait(false);
                _activeBackend = requestedBackend;
                return;
            }
            catch (Exception ex) when (requestedBackend == ComputeBackend.Auto &&
                (ex is InvalidOperationException or OperationCanceledException) &&
                !cancellationToken.IsCancellationRequested)
            {
                // A Vulkan GPU can enumerate but fail to allocate large model buffers; fall back to CPU cleanly.
            }
        }

        await StartServerAsync(
                executablePath,
                normalizedModelPath,
                useCpu: true,
                backendSpec,
                cancellationToken)
            .ConfigureAwait(false);
        _activeBackend = requestedBackend;
    }

    private async Task StartServerAsync(
        string executablePath,
        string modelPath,
        bool useCpu,
        CrispAsrBackendSpec backendSpec,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        string apiKey = Guid.NewGuid().ToString("N");
        var endpoint = new Uri($"http://127.0.0.1:{port}/");

        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!
        };

        // Pass the loopback API key via environment variable rather than CLI flags.
        start.Environment["CRISPASR_API_KEYS"] = apiKey;

        start.ArgumentList.Add("--server");
        start.ArgumentList.Add("--host");
        start.ArgumentList.Add("127.0.0.1");
        start.ArgumentList.Add("--port");
        start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add(modelPath);
        start.ArgumentList.Add("--no-warmup");
        start.ArgumentList.Add("-t");
        start.ArgumentList.Add(Math.Clamp(Environment.ProcessorCount / 2, 2, 8).ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(backendSpec.BackendName))
        {
            start.ArgumentList.Add("--backend");
            start.ArgumentList.Add(backendSpec.BackendName);
        }

        if (useCpu)
        {
            start.Environment["VK_LOADER_DRIVERS_DISABLE"] = "*";
            start.ArgumentList.Add("--no-gpu");
            start.ArgumentList.Add("--gpu-backend");
            start.ArgumentList.Add("cpu");
        }

        Process process = Process.Start(start)
            ?? throw new InvalidOperationException("The local CrispASR transcription runtime could not start.");

        // Drain stdout/stderr without retaining transcript content in diagnostics.
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        _process = process;
        _activeApiKey = apiKey;
        _activeEndpoint = endpoint;

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            while (true)
            {
                startup.Token.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"The local CrispASR runtime exited during startup (exit code {process.ExitCode}).");
                }

                try
                {
                    using var healthRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "health"));
                    using HttpResponseMessage healthResponse = await _http
                        .SendAsync(healthRequest, startup.Token)
                        .ConfigureAwait(false);
                    if (healthResponse.IsSuccessStatusCode)
                    {
                        break;
                    }
                }
                catch (HttpRequestException)
                {
                }

                await Task.Delay(120, startup.Token).ConfigureAwait(false);
            }

            _activeModelPath = modelPath;
            _activeBackendName = backendSpec.BackendName;
        }
        catch
        {
            StopProcess();
            throw;
        }
    }

    private async Task<string> SendTranscriptionRequestAsync(
        CrispAsrTranscriptionRequest request,
        CrispAsrBackendSpec backendSpec,
        CancellationToken cancellationToken)
    {
        if (_activeEndpoint is null || string.IsNullOrEmpty(_activeApiKey))
        {
            throw new InvalidOperationException("CrispASR server is not running.");
        }

        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(request.WavAudio);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "dictation.wav");
        content.Add(new StringContent("verbose_json"), "response_format");
        content.Add(new StringContent("true"), "punctuation");

        if (!string.IsNullOrWhiteSpace(request.Language) &&
            !string.Equals(request.Language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            content.Add(new StringContent(request.Language), "language");
        }

        string? hintsText = FormatRecognitionHints(request.RecognitionHints);
        if (!string.IsNullOrWhiteSpace(hintsText))
        {
            if (backendSpec.UsesContextField)
            {
                content.Add(new StringContent(hintsText), "context");
            }
            else
            {
                content.Add(new StringContent(hintsText), "prompt");
            }
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(_activeEndpoint, "v1/audio/transcriptions"))
        {
            Content = content
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _activeApiKey);

        using HttpResponseMessage response = await _http
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"CrispASR transcription request failed with status {(int)response.StatusCode}.");
        }

        return body;
    }

    internal static string? FormatRecognitionHints(RecognitionHints? hints)
    {
        if (hints is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(hints.InitialPrompt))
        {
            return hints.InitialPrompt.Trim();
        }

        if (hints.Terms is { Count: > 0 })
        {
            string joined = string.Join(", ", hints.Terms.Where(term => !string.IsNullOrWhiteSpace(term)));
            return string.IsNullOrWhiteSpace(joined) ? null : joined;
        }

        return null;
    }

    private void StopProcess()
    {
        Process? process = _process;
        _process = null;
        _activeModelPath = null;
        _activeBackend = null;
        _activeBackendName = null;
        _activeApiKey = null;
        _activeEndpoint = null;

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}
