using System.Net;
using System.Text.Json;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

public sealed class BufferTests : IDisposable
{
    private readonly AgentTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static InferenceWindow Window(int n) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow.AddSeconds(-10), DateTimeOffset.UtcNow, n, n, 0, 0, 1, 1, 2, 3, 1000, 100, null, null, null);

    [Fact]
    public void Windows_persist_across_restart_and_are_drained_oldest_first()
    {
        var path = Path.Combine(_kit.Root, "buffer.db");
        var ids = new List<Guid>();
        using (var buffer = new SqliteBuffer(path, 16))
        {
            for (var i = 0; i < 5; i++)
            {
                var w = Window(i);
                ids.Add(w.BatchId);
                buffer.Enqueue(BufferKind.InferenceWindow, w.BatchId, JsonSerializer.SerializeToUtf8Bytes(w, AgentJsonContext.Default.InferenceWindow));
            }

            buffer.Enqueue(BufferKind.InferenceWindow, ids[0], [1]); // duplicate id ignored
            Assert.Equal(5, buffer.Count(BufferKind.InferenceWindow));
        }

        using var reopened = new SqliteBuffer(path, 16);
        Assert.Equal(5, reopened.Count());
        var page = reopened.Peek(BufferKind.InferenceWindow, 3);
        Assert.Equal(ids.Take(3), page.Select(p => p.ItemId));
        reopened.Remove(page.Select(p => p.ItemId));
        Assert.Equal(2, reopened.Count());
        Assert.Equal(ids[3], reopened.Peek(BufferKind.InferenceWindow, 1)[0].ItemId);
    }

    [Fact]
    public void Buffer_is_bounded_and_drops_device_samples_before_windows_and_never_progress()
    {
        using var buffer = new SqliteBuffer(Path.Combine(_kit.Root, "bounded.db"), 1);
        var payload = new byte[64 * 1024];
        buffer.Enqueue(BufferKind.Progress, Guid.CreateVersion7(), payload);
        for (var i = 0; i < 10; i++)
        {
            buffer.Enqueue(BufferKind.DeviceSample, Guid.CreateVersion7(), payload);
        }

        for (var i = 0; i < 10; i++)
        {
            buffer.Enqueue(BufferKind.InferenceWindow, Guid.CreateVersion7(), payload);
        }

        Assert.True(buffer.PayloadBytes() <= 1024 * 1024);
        Assert.Equal(1, buffer.Count(BufferKind.Progress));
        Assert.Equal(10, buffer.Count(BufferKind.InferenceWindow)); // newer windows kept
        Assert.Equal(5, buffer.Count(BufferKind.DeviceSample)); // oldest samples evicted first
    }

    [Fact]
    public async Task Uploader_resumes_after_reconnect_without_duplicates_and_keeps_unacknowledged_items()
    {
        using var buffer = new SqliteBuffer(Path.Combine(_kit.Root, "upload.db"), 16);
        var windows = Enumerable.Range(0, 450).Select(Window).ToList();
        foreach (var w in windows)
        {
            buffer.Enqueue(BufferKind.InferenceWindow, w.BatchId, JsonSerializer.SerializeToUtf8Bytes(w, AgentJsonContext.Default.InferenceWindow));
        }

        var received = new List<Guid>();
        var online = false;
        var handler = new FakeHttpHandler((request, _) =>
        {
            if (!online)
            {
                throw new HttpRequestException("network down");
            }

            if (request.RequestUri!.AbsolutePath == "/api/telemetry/inference")
            {
                var batch = JsonSerializer.Deserialize(request.Content!.ReadAsStream(), AgentJsonContext.Default.InferenceTelemetryBatch)!;
                var ids = batch.Windows.Select(w => w.BatchId).ToList();
                var duplicates = ids.Count(received.Contains);
                received.AddRange(ids.Where(id => !received.Contains(id)));
                var ack = new TelemetryAck(ids, ids.Count - duplicates, duplicates);
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(ack, AgentJsonContext.Default.TelemetryAck)) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var certStore = new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance);
        using var api = new PlatformApiClient(_kit.OptionsWrapper, certStore, NullLogger<PlatformApiClient>.Instance, handler);
        var uploader = new TelemetryUploader(api, new NoBroker(), buffer, new FaultInjection(), _kit.State, NullLogger<TelemetryUploader>.Instance);

        Assert.False(await uploader.DrainOnceAsync(CancellationToken.None));
        Assert.Equal(450, buffer.Count());

        online = true;
        Assert.True(await uploader.DrainOnceAsync(CancellationToken.None));
        Assert.Equal(0, buffer.Count());
        Assert.Equal(450, received.Count);
        Assert.Equal(windows.Select(w => w.BatchId), received); // oldest first, no duplicates
        Assert.Equal(3, handler.Calls - 1); // 200 + 200 + 50 after the failed attempt
    }

    [Fact]
    public async Task Windows_the_platform_can_never_store_are_dropped_and_do_not_block_the_queue()
    {
        using var buffer = new SqliteBuffer(Path.Combine(_kit.Root, "rejected.db"), 16);
        var windows = Enumerable.Range(0, 210).Select(Window).ToList();
        foreach (var w in windows)
        {
            buffer.Enqueue(BufferKind.InferenceWindow, w.BatchId, JsonSerializer.SerializeToUtf8Bytes(w, AgentJsonContext.Default.InferenceWindow));
        }

        var stored = 0;
        var handler = new FakeHttpHandler((request, _) =>
        {
            var ids = JsonSerializer.Deserialize(request.Content!.ReadAsStream(), AgentJsonContext.Default.InferenceTelemetryBatch)!.Windows.Select(w => w.BatchId).ToList();
            var bad = ids.Where(id => id == windows[0].BatchId).ToList();
            stored += ids.Count - bad.Count;
            var ack = new TelemetryAck(ids.Except(bad).ToList(), ids.Count - bad.Count, 0, bad.Count == 0 ? null : bad);
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(ack, AgentJsonContext.Default.TelemetryAck)) };
        });
        using var api = new PlatformApiClient(_kit.OptionsWrapper, new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance), NullLogger<PlatformApiClient>.Instance, handler);
        var uploader = new TelemetryUploader(api, new NoBroker(), buffer, new FaultInjection(), _kit.State, NullLogger<TelemetryUploader>.Instance);

        Assert.True(await uploader.DrainOnceAsync(CancellationToken.None));
        Assert.Equal(0, buffer.Count());
        Assert.Equal(209, stored);
    }
}
