using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace EdgeAI.Integration.Adapters;

public sealed record HttpJsonSettings(Uri? Url, string Auth, string? SecretName, string? HeaderName, string? UserName, TimeSpan Timeout, IReadOnlyList<JsonPoint> Points)
{
    public static readonly IReadOnlyList<string> AuthKinds = ["none", "bearer", "basic", "header"];

    public static HttpJsonSettings Read(SettingsReader reader, IReadOnlyDictionary<string, string> secrets, bool checkSecrets)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var text = reader.Text("url", maxLength: 2048);
        Uri? url = null;
        if (text.Length > 0 && (!Uri.TryCreate(text, UriKind.Absolute, out url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)))
        {
            reader.Problem("url", "must be an http or https address.");
            url = null;
        }

        if (url is not null && url.UserInfo.Length > 0)
        {
            reader.Problem("url", "must not contain a user name or password. Use \"auth\" and a secret.");
        }

        var auth = reader.OneOf("auth", AuthKinds, "none");
        var secret = reader.SecretName("secret", secrets, checkSecrets);
        if (auth != "none" && secret is null)
        {
            reader.Problem("secret", $"is required for auth \"{auth}\".");
        }

        var header = reader.OptionalText("headerName");
        if (auth == "header" && header is null)
        {
            reader.Problem("headerName", "is required for auth \"header\".");
        }

        var user = reader.OptionalText("userName");
        if (auth == "basic" && user is null)
        {
            reader.Problem("userName", "is required for auth \"basic\".");
        }

        return new HttpJsonSettings(url, auth, secret, header, user, TimeSpan.FromSeconds(reader.Integer("timeoutSeconds", 1, 120, 10)), reader.List("points", JsonPoint.Read));
    }
}

/// <summary>
/// Reads a device, or the vendor's service in front of it, through an HTTP interface that answers with JSON (POS and ticketing back
/// ends, trackers, meters with a web interface). One request per poll; every configured metric is taken from the same answer.
/// </summary>
public sealed class HttpJsonAdapter(HttpMessageHandler? handler = null, TimeProvider? time = null) : IDeviceAdapter
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public AdapterDescriptor Descriptor { get; } = new("http-json", "HTTP / REST (JSON)", "HTTP/REST", AdapterFamily.IotProtocol, IntegrationMode.ExternalAdapterDevice,
        SupportsDiscovery: false, SupportsIdentification: false, "1.0",
        "Polls an HTTP or HTTPS address that answers with JSON and takes the configured fields as metrics. Authentication: none, bearer token, basic, or a header with a key.");

    public ConfigurationValidation Validate(AdapterConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var reader = new SettingsReader(configuration.Settings);
        HttpJsonSettings.Read(reader, configuration.Secrets, checkSecrets: false);
        return reader.Result;
    }

    public Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(AdapterConfiguration scope, CancellationToken ct) =>
        throw new AdapterException(ErrorCategory.NotSupported, "http.discovery_not_supported", "An HTTP interface cannot be discovered. Enter its address.", transient: false, severity: ErrorSeverity.Info);

    public async Task<IDeviceConnection> ConnectAsync(AdapterConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var reader = new SettingsReader(configuration.Settings);
        var settings = HttpJsonSettings.Read(reader, configuration.Secrets, checkSecrets: true);
        if (!reader.Result.IsValid || settings.Url is null)
        {
            throw new AdapterException(ErrorCategory.Configuration, "http.invalid_configuration", "The adapter settings of this device are not valid.",
                string.Join("; ", reader.Problems.Select(p => $"{p.Field}: {p.Message}")), transient: false);
        }

        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = settings.Timeout;
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var secret = settings.SecretName is null ? null : configuration.Secrets[settings.SecretName];
        switch (settings.Auth)
        {
            case "bearer":
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                break;
            case "basic":
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.UserName}:{secret}")));
                break;
            case "header":
                http.DefaultRequestHeaders.TryAddWithoutValidation(settings.HeaderName!, secret);
                break;
            default:
                break;
        }

        var connection = new HttpJsonConnection(http, settings, _time);
        try
        {
            // The first read proves the address and the credentials; without it "connected" would mean nothing for HTTP.
            await connection.ProbeAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

internal sealed class HttpJsonConnection(HttpClient http, HttpJsonSettings settings, TimeProvider time) : IDeviceConnection
{
    private const int MaxPayloadBytes = 1024 * 1024;
    private HttpStatusCode? _lastStatus;
    private DateTimeOffset? _lastSuccess;
    private ReadResult? _probe;

    public ConnectionState State { get; private set; } = ConnectionState.Connecting;

    public Task<DeviceIdentity> IdentifyAsync(CancellationToken ct) => Task.FromResult(DeviceIdentity.Unknown);

    public async Task ProbeAsync(CancellationToken ct) => _probe = await FetchAsync(ct);

    public async Task<ReadResult> ReadAsync(CancellationToken ct)
    {
        if (_probe is { } first)
        {
            _probe = null;
            return first;
        }

        return await FetchAsync(ct);
    }

    public Task<ConnectionDiagnostics> DiagnoseAsync(CancellationToken ct)
    {
        var details = new Dictionary<string, string> { ["url"] = settings.Url!.GetLeftPart(UriPartial.Path), ["auth"] = settings.Auth };
        if (_lastStatus is { } status)
        {
            details["lastHttpStatus"] = ((int)status).ToString(CultureInfo.InvariantCulture);
        }

        if (_lastSuccess is { } success)
        {
            details["lastSuccessfulRead"] = success.ToString("O", CultureInfo.InvariantCulture);
        }

        return Task.FromResult(new ConnectionDiagnostics(State, details));
    }

    public ValueTask DisposeAsync()
    {
        State = ConnectionState.Disconnected;
        http.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<ReadResult> FetchAsync(CancellationToken ct)
    {
        byte[] body;
        try
        {
            using var response = await http.GetAsync(settings.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            _lastStatus = response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                State = ConnectionState.Faulted;
                throw new AdapterException(ErrorCategory.Authentication, "http.authentication_failed", "The interface rejected the credentials.", $"HTTP {(int)response.StatusCode}", transient: false);
            }

            if (!response.IsSuccessStatusCode)
            {
                var server = (int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
                throw new AdapterException(server ? ErrorCategory.Device : ErrorCategory.Configuration, $"http.status_{(int)response.StatusCode}",
                    server ? "The interface reported a failure." : "The interface rejected the request.", $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}", transient: server);
            }

            if (response.Content.Headers.ContentLength > MaxPayloadBytes)
            {
                throw new AdapterException(ErrorCategory.DataQuality, "http.payload_too_large", "The answer of the interface is larger than 1 MB.", transient: false);
            }

            body = await response.Content.ReadAsByteArrayAsync(ct);
            if (body.Length > MaxPayloadBytes)
            {
                throw new AdapterException(ErrorCategory.DataQuality, "http.payload_too_large", "The answer of the interface is larger than 1 MB.", transient: false);
            }
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AdapterException(ErrorCategory.Timeout, "http.timeout", "The interface did not answer in time.", ex.Message, inner: ex);
        }
        catch (HttpRequestException ex)
        {
            State = ConnectionState.Faulted;
            throw new AdapterException(ErrorCategory.Connection, "http.request_failed", "The interface could not be reached.", ex.Message, inner: ex);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new AdapterException(ErrorCategory.DataQuality, "http.invalid_json", "The interface did not answer with JSON.", ex.Message, inner: ex);
        }

        using (document)
        {
            var now = time.GetUtcNow();
            State = ConnectionState.Connected;
            _lastSuccess = now;
            return new ReadResult([.. settings.Points.Select(p => p.Extract(document.RootElement, now))], body, "application/json");
        }
    }
}
