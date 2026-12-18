using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace EdgeAI.DemoRunner;

/// <summary>Console user session; signs in again before the access token expires.</summary>
internal sealed class PlatformClient : IDisposable
{
    private static readonly TimeSpan SessionAge = TimeSpan.FromMinutes(10);
    private readonly DemoOptions _options;
    private readonly HttpClient _http;
    private DateTimeOffset _signedInAt;

    public PlatformClient(DemoOptions options)
    {
        _options = options;
        var handler = new HttpClientHandler();
        if (options.Ca is not null)
        {
            var roots = new X509Certificate2Collection();
            roots.ImportFromPemFile(options.Ca);
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
            {
                if (errors == System.Net.Security.SslPolicyErrors.None)
                {
                    return true;
                }

                if (certificate is null || errors.HasFlag(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch))
                {
                    return false;
                }

                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.AddRange(roots);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(certificate);
            };
        }

        _http = new HttpClient(handler) { BaseAddress = new Uri(options.Api), Timeout = TimeSpan.FromMinutes(2) };
    }

    public async Task LoginAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("/api/auth/login", new { username = _options.User, password = _options.Password }, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoException($"Sign-in failed with status {(int)response.StatusCode}");
        }

        var token = (string)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["accessToken"]!;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _signedInAt = DateTimeOffset.UtcNow;
    }

    public Task<JsonNode> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    public Task<JsonNode> PostAsync(string path, object? body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, JsonContent.Create(body ?? new { }), ct);

    public Task<JsonNode> PutAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Put, path, JsonContent.Create(body), ct);

    public async Task<JsonNode> UploadAsync(string path, string file, IReadOnlyDictionary<string, string> fields, IEnumerable<string> deviceClassIds, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(await File.ReadAllBytesAsync(file, ct));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", Path.GetFileName(file));
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        foreach (var id in deviceClassIds)
        {
            form.Add(new StringContent(id), "targetDeviceClassIds");
        }

        return await SendAsync(HttpMethod.Post, path, form, ct);
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _signedInAt > SessionAge)
        {
            await LoginAsync(ct);
        }

        using var request = new HttpRequestMessage(method, path) { Content = content };
        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoException($"{method} {path} returned {(int)response.StatusCode}: {(body.Length > 400 ? body[..400] : body)}");
        }

        return string.IsNullOrWhiteSpace(body) ? new JsonObject() : JsonNode.Parse(body)!;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Starts one real agent process per simulated gateway, each with its own identity, models and buffer.</summary>
internal sealed class AgentFleet(DemoOptions options) : IDisposable
{
    private readonly List<(Process Process, StreamWriter Log)> _agents = [];

    private string Folder(string code) => Path.Combine(options.Data, code);

    public bool IsEnrolled(string code) => File.Exists(Path.Combine(Folder(code), "identity", "device.id"));

    /// <summary>Fails with the last log line when an agent has stopped, instead of waiting for a device that cannot come online.</summary>
    public void ThrowIfStopped()
    {
        foreach (var (process, log) in _agents)
        {
            if (process.HasExited)
            {
                throw new DemoException($"An agent process stopped with exit code {process.ExitCode}; see {((FileStream)log.BaseStream).Name}");
            }
        }
    }

    public void Start(string code, string deviceClass, string? token)
    {
        var folder = Folder(code);
        Directory.CreateDirectory(folder);
        var dll = options.Agent.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(dll ? "dotnet" : options.Agent)
        {
            WorkingDirectory = Path.GetDirectoryName(options.Agent)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (dll)
        {
            info.ArgumentList.Add(options.Agent);
        }

        void Set(string name, string value) => info.Environment["EDGEAGENT_Agent__" + name] = value;
        Set("ApiBaseUrl", options.Api);
        var broker = options.Mqtt?.Split(':');
        Set("MqttHost", broker?[0] ?? string.Empty); // empty: commands over HTTPS only
        Set("MqttPort", broker?[1] ?? "8883");
        Set("DeviceCode", code);
        Set("DeviceName", "Demo gateway " + code[^3..]);
        Set("DeviceClassCode", deviceClass);
        Set("SensorSource", "simulated"); // the demonstration fleet has no sensors; the platform shows these devices as simulated
        Set("DataDirectory", folder);
        Set("EnrollmentTokenFile", Path.Combine(folder, "enrollment.token"));
        Set("InferenceThreads", 1.ToString(CultureInfo.InvariantCulture));
        if (options.Ca is not null)
        {
            Set("CaCertificateFile", options.Ca);
        }

        if (token is not null)
        {
            File.WriteAllText(Path.Combine(folder, "enrollment.token"), token); // deleted by the agent after registration
        }

        info.Environment.Remove("EDGEAI_DEMO_PASSWORD");
        var log = new StreamWriter(Path.Combine(folder, "agent.log"), append: true) { AutoFlush = true };
        var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Write(log, e.Data);
        process.ErrorDataReceived += (_, e) => Write(log, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _agents.Add((process, log));
    }

    private static void Write(StreamWriter log, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (log)
        {
            log.WriteLine(line);
        }
    }

    /// <summary>Stops only the processes started by this run.</summary>
    public void Dispose()
    {
        foreach (var (process, log) in _agents)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }

            process.Dispose();
            lock (log)
            {
                log.Dispose();
            }
        }
    }
}
