using EdgeAI.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>FileSystem (dev/tests) or Minio.</summary>
    public string Provider { get; set; } = "FileSystem";
    public FileSystemStorageOptions FileSystem { get; set; } = new();
    public MinioStorageOptions Minio { get; set; } = new();
}

public sealed class FileSystemStorageOptions
{
    /// <summary>Root directory; defaults to a folder under the local application data directory.</summary>
    public string Root { get; set; } = string.Empty;
}

public sealed class MinioStorageOptions
{
    public string Endpoint { get; set; } = string.Empty;
    public bool UseSsl { get; set; }
    public string Bucket { get; set; } = "edgeai";
    /// <summary>Comes from Vault / environment, never from appsettings.</summary>
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    /// <summary>Optional endpoint used in presigned URLs when clients reach MinIO through a different host than the API does.</summary>
    public string? PublicEndpoint { get; set; }
}

/// <summary>Directory-backed storage for development and tests. Keys are sanitised so a key can never escape the root.</summary>
public sealed class FileSystemObjectStorage : IObjectStorage
{
    private readonly string _root;

    public FileSystemObjectStorage(IOptions<StorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var root = options.Value.FileSystem.Root;
        _root = Path.GetFullPath(string.IsNullOrWhiteSpace(root)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "edgeai", "storage")
            : root);
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".uploading-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(file, ct);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    public Task<StoredObject> GetAsync(string key, CancellationToken ct)
    {
        var path = Resolve(key);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Object '{key}' does not exist.", key);
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult(new StoredObject(stream, stream.Length, "application/octet-stream"));
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct) => Task.FromResult(File.Exists(Resolve(key)));

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        var path = Resolve(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public Task<Uri?> TryGetPresignedDownloadUrlAsync(string key, TimeSpan ttl, CancellationToken ct) => Task.FromResult<Uri?>(null);

    private string Resolve(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var segments = key.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw new ArgumentException("Invalid object key.", nameof(key));
        }

        var full = Path.GetFullPath(Path.Combine([_root, .. segments]));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid object key.", nameof(key));
        }

        return full;
    }
}
