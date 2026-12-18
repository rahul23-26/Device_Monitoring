using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.Shared.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Deployment;

/// <summary>
/// Downloads a package to the downloads directory in HTTP Range pieces, continues after a broken connection from the bytes
/// already received, retries with exponential backoff and checks size and SHA-256 before handing it on.
/// </summary>
public sealed class PackageDownloader(IOptions<AgentOptions> options, PlatformApiClient api, ILogger<PackageDownloader> logger)
{
    private readonly AgentOptions _options = options.Value;

    public async Task<string> DownloadAsync(Guid packageId, string url, string expectedSha256, long expectedSize, CancellationToken ct)
    {
        Directory.CreateDirectory(_options.DownloadsDirectory);
        var destination = Path.Combine(_options.DownloadsDirectory, packageId + ".edgepkg");

        // Already have a verified copy (e.g. retry after a crash during install)?
        if (File.Exists(destination) && await MatchesAsync(destination, expectedSha256, expectedSize, ct))
        {
            logger.LogInformation("Package {PackageId} already downloaded and intact", packageId);
            return destination;
        }

        // The partial file stays between attempts (and between deployments of the same package): every attempt continues
        // where the previous one stopped, in pieces of Agent:DownloadChunkBytes.
        var temp = destination + ".part";
        var attempt = 0;
        var attempts = 0;
        while (true)
        {
            attempt++;
            attempts++;
            var before = Length(temp);
            try
            {
                await api.DownloadToFileAsync(url, temp, expectedSize, _options.DownloadChunkBytes, null, ct);
                if (!await MatchesAsync(temp, expectedSha256, expectedSize, ct))
                {
                    File.Delete(temp);
                    throw new DeploymentException("checksum_mismatch", "Downloaded package does not match the announced SHA-256/size.");
                }

                File.Move(temp, destination, overwrite: true);
                logger.LogInformation("Downloaded package {PackageId} ({Size} bytes) in {Attempts} attempt(s)", packageId, expectedSize, attempts);
                return destination;
            }
            catch (DeploymentException) when (attempt >= _options.DownloadRetryCount)
            {
                throw;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && IsRetryable(ex) && (attempt < _options.DownloadRetryCount || Length(temp) > before))
            {
                var kept = Length(temp);
                if (kept > before)
                {
                    // Bytes arrived before the connection broke: they are kept, and an attempt that made progress does not use up a retry.
                    attempt = 0;
                }

                var delay = TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Max(1, attempt))));
                logger.LogWarning("Download attempt {Attempt} for {PackageId} stopped at {Kept} of {Size} bytes ({Error}); continuing in {Delay}", attempts, packageId, kept, expectedSize, ex.Message, delay);
                await Task.Delay(delay, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new DeploymentException("download_failed", $"Download failed after {attempts} attempt(s): {ex.Message}", ex);
            }
        }
    }

    private static long Length(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static bool IsRetryable(Exception ex) => ex switch
    {
        PlatformApiException p => p.IsTransient,
        HttpRequestException => true,
        IOException => true,
        TaskCanceledException => true,
        DeploymentException d => d.Code == "checksum_mismatch",
        _ => false,
    };

    private static async Task<bool> MatchesAsync(string path, string sha256, long size, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists || (size > 0 && info.Length != size))
        {
            return false;
        }

        await using var stream = File.OpenRead(path);
        return Sha256Hex.Equals(await Sha256Hex.ComputeAsync(stream, ct), sha256);
    }
}

public sealed class DeploymentException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}
