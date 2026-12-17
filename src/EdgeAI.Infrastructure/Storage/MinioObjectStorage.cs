using EdgeAI.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;

namespace EdgeAI.Infrastructure.Storage;

/// <summary>MinIO / S3-compatible storage. The bucket is created on first use; presigned GET URLs let agents download without API credentials.</summary>
public sealed class MinioObjectStorage : IObjectStorage, IDisposable
{
    private readonly IMinioClient _client;
    private readonly IMinioClient? _publicClient;
    private readonly MinioStorageOptions _options;
    private readonly ILogger<MinioObjectStorage> _logger;
    private readonly SemaphoreSlim _bucketLock = new(1, 1);
    private bool _bucketReady;

    public MinioObjectStorage(IOptions<StorageOptions> options, ILogger<MinioObjectStorage> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Minio;
        _logger = logger;
        if (string.IsNullOrWhiteSpace(_options.Endpoint) || string.IsNullOrWhiteSpace(_options.AccessKey) || string.IsNullOrWhiteSpace(_options.SecretKey))
        {
            throw new InvalidOperationException("Storage:Minio:Endpoint, AccessKey and SecretKey must be configured (credentials come from Vault or EDGEAI_Storage__Minio__* variables).");
        }

        _client = Build(_options.Endpoint);
        _publicClient = string.IsNullOrWhiteSpace(_options.PublicEndpoint) ? null : Build(_options.PublicEndpoint);
    }

    private IMinioClient Build(string endpoint)
    {
        var builder = new MinioClient().WithEndpoint(endpoint).WithCredentials(_options.AccessKey, _options.SecretKey);
        if (_options.UseSsl)
        {
            builder = builder.WithSSL();
        }

        return builder.Build();
    }

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        await EnsureBucketAsync(ct);
        var args = new PutObjectArgs().WithBucket(_options.Bucket).WithObject(key).WithContentType(contentType);
        if (content.CanSeek)
        {
            args = args.WithStreamData(content).WithObjectSize(content.Length - content.Position);
        }
        else
        {
            // Unknown length: buffer so MinIO receives a sized upload (model files are bounded by upload.max_model_size_mb).
            var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct);
            buffer.Position = 0;
            args = args.WithStreamData(buffer).WithObjectSize(buffer.Length);
        }

        await _client.PutObjectAsync(args, ct);
    }

    public async Task<StoredObject> GetAsync(string key, CancellationToken ct)
    {
        await EnsureBucketAsync(ct);
        var stat = await _client.StatObjectAsync(new StatObjectArgs().WithBucket(_options.Bucket).WithObject(key), ct);
        var buffer = new MemoryStream();
        await _client.GetObjectAsync(new GetObjectArgs().WithBucket(_options.Bucket).WithObject(key).WithCallbackStream((s, token) => s.CopyToAsync(buffer, token)), ct);
        buffer.Position = 0;
        return new StoredObject(buffer, stat.Size, stat.ContentType ?? "application/octet-stream");
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct)
    {
        try
        {
            await _client.StatObjectAsync(new StatObjectArgs().WithBucket(_options.Bucket).WithObject(key), ct);
            return true;
        }
        catch (ObjectNotFoundException)
        {
            return false;
        }
        catch (BucketNotFoundException)
        {
            return false;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct) =>
        await _client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(_options.Bucket).WithObject(key), ct);

    public async Task<Uri?> TryGetPresignedDownloadUrlAsync(string key, TimeSpan ttl, CancellationToken ct)
    {
        var client = _publicClient ?? _client;
        var url = await client.PresignedGetObjectAsync(new PresignedGetObjectArgs().WithBucket(_options.Bucket).WithObject(key).WithExpiry((int)Math.Clamp(ttl.TotalSeconds, 1, 7 * 24 * 3600)));
        return new Uri(url);
    }

    private async Task EnsureBucketAsync(CancellationToken ct)
    {
        if (_bucketReady)
        {
            return;
        }

        await _bucketLock.WaitAsync(ct);
        try
        {
            if (!_bucketReady)
            {
                if (!await _client.BucketExistsAsync(new BucketExistsArgs().WithBucket(_options.Bucket), ct))
                {
                    _logger.LogInformation("Creating MinIO bucket {Bucket}", _options.Bucket);
                    await _client.MakeBucketAsync(new MakeBucketArgs().WithBucket(_options.Bucket), ct);
                }

                _bucketReady = true;
            }
        }
        finally
        {
            _bucketLock.Release();
        }
    }

    public void Dispose()
    {
        _bucketLock.Dispose();
        _client.Dispose();
        _publicClient?.Dispose();
    }
}
