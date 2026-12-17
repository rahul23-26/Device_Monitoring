namespace EdgeAI.Application.Abstractions;

public sealed record StoredObject(Stream Content, long Length, string ContentType) : IDisposable
{
    public void Dispose() => Content.Dispose();
}

/// <summary>
/// Binary blob storage for model files and packages (MinIO/S3 in deployments, a directory in dev and tests).
/// Keys are server-generated and never derived from user input.
/// </summary>
public interface IObjectStorage
{
    Task PutAsync(string key, Stream content, string contentType, CancellationToken ct);
    Task<StoredObject> GetAsync(string key, CancellationToken ct);
    Task<bool> ExistsAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);

    /// <summary>A time-limited URL a client can download from directly, or null when the backend cannot presign (the API then streams the object itself).</summary>
    Task<Uri?> TryGetPresignedDownloadUrlAsync(string key, TimeSpan ttl, CancellationToken ct);
}
