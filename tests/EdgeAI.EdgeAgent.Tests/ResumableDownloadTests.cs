using System.Net;
using System.Net.Http.Headers;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>Packages arrive in HTTP Range pieces; a broken connection costs the bytes in flight, never the bytes already received.</summary>
public sealed class ResumableDownloadTests : IDisposable
{
    private const string PackageUrl = "https://platform.test/packages/p.edgepkg";
    private readonly AgentTestKit _kit = new();
    private readonly RecordingReporter _reporter = new();
    private readonly List<long?> _rangeStarts = [];

    public ResumableDownloadTests() => _kit.Options.DownloadChunkBytes = 1000;

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task Broken_connection_continues_from_the_bytes_already_received()
    {
        var package = _kit.BuildPackage();
        Assert.True(package.Bytes.Length > 2500, $"the package must span several pieces ({package.Bytes.Length} bytes)");
        // The second piece breaks after 300 bytes.
        using var executor = CreateExecutor((request, n) => Serve(package.Bytes, request, breakAfter: n == 2 ? 300 : null));

        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);

        Assert.Equal(ProgressStatus.Healthy, result.Status);
        Assert.Equal([0L, 1000L, 1300L], _rangeStarts.Take(3));
        Assert.Single(_rangeStarts, s => s == 0);
        Assert.Equal(package.Manifest.VersionId, _kit.State.CurrentVersionId);
    }

    [Fact]
    public async Task Partial_file_of_an_earlier_attempt_is_continued()
    {
        var package = _kit.BuildPackage();
        await WritePartAsync(package, package.Bytes[..500]);
        using var executor = CreateExecutor((request, _) => Serve(package.Bytes, request));

        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);

        Assert.Equal(ProgressStatus.Healthy, result.Status);
        Assert.Equal(500, _rangeStarts[0]);
    }

    [Fact]
    public async Task Partial_file_that_is_not_the_package_fails_the_checksum_and_is_fetched_again()
    {
        var package = _kit.BuildPackage();
        await WritePartAsync(package, new byte[500]);
        using var executor = CreateExecutor((request, _) => Serve(package.Bytes, request));

        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);

        Assert.Equal(ProgressStatus.Healthy, result.Status);
        Assert.Equal(500, _rangeStarts[0]);
        Assert.Contains(0L, _rangeStarts);
    }

    [Fact]
    public async Task Server_without_range_support_sends_the_whole_file_which_replaces_the_partial_one()
    {
        var package = _kit.BuildPackage();
        await WritePartAsync(package, new byte[500]);
        using var executor = CreateExecutor((request, _) =>
        {
            _rangeStarts.Add(request.Headers.Range?.Ranges.Single().From);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(package.Bytes) };
        });

        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);

        Assert.Equal(ProgressStatus.Healthy, result.Status);
        Assert.Single(_rangeStarts);
    }

    private async Task WritePartAsync(AgentTestKit.BuiltPackage package, byte[] bytes)
    {
        Directory.CreateDirectory(_kit.Options.DownloadsDirectory);
        await File.WriteAllBytesAsync(Path.Combine(_kit.Options.DownloadsDirectory, package.Manifest.PackageId + ".edgepkg.part"), bytes);
    }

    private DeploymentExecutor CreateExecutor(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
    {
        var handler = new FakeHttpHandler((request, n) => request.RequestUri!.AbsoluteUri == PackageUrl
            ? responder(request, n)
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no such package") });
        var certStore = new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance);
        var api = new PlatformApiClient(_kit.OptionsWrapper, certStore, NullLogger<PlatformApiClient>.Instance, handler);
        var downloader = new PackageDownloader(_kit.OptionsWrapper, api, NullLogger<PackageDownloader>.Instance);
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        var health = new HealthChecker(() => new OnnxInProcessRuntime(), NullLogger<HealthChecker>.Instance);
        return new DeploymentExecutor(_kit.OptionsWrapper, downloader, store, health, _reporter, _kit.State, NullLogger<DeploymentExecutor>.Instance);
    }

    /// <summary>Answers a Range request with 206 and the piece, like the platform's download endpoint; optionally the connection breaks mid-piece.</summary>
    private HttpResponseMessage Serve(byte[] bytes, HttpRequestMessage request, int? breakAfter = null)
    {
        var range = request.Headers.Range?.Ranges.Single();
        _rangeStarts.Add(range?.From);
        if (range?.From is not { } from)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }

        if (from >= bytes.Length)
        {
            return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new StringContent(string.Empty) };
        }

        var to = Math.Min(range.To ?? bytes.Length - 1, bytes.Length - 1);
        var piece = bytes[(int)from..((int)to + 1)];
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new StreamContent(breakAfter is { } n ? new BrokenStream(piece, n) : new MemoryStream(piece)),
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, bytes.Length);
        return response;
    }

    /// <summary>Delivers the first bytes of a piece, then fails like a dropped connection.</summary>
    private sealed class BrokenStream(byte[] data, int breakAfter) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var end = Math.Min(breakAfter, data.Length);
            if (_position >= end)
            {
                throw new IOException("Connection reset by peer (test).");
            }

            var n = Math.Min(count, end - _position);
            Array.Copy(data, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
