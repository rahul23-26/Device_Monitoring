using System.Net;
using System.Net.Http.Json;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>The agent asks the platform which model it should run and installs it; pushed commands are not needed for that.</summary>
public sealed class TargetPollerTests : IDisposable
{
    private const string PackageUrl = "https://platform.test/packages/p.edgepkg";
    private readonly AgentTestKit _kit = new();
    private readonly RecordingReporter _reporter = new();
    private readonly FaultInjection _faults = new();
    private readonly Queue<Func<HttpResponseMessage>> _targetAnswers = new();
    private readonly List<string> _targetQueries = [];
    private int _targetCalls;

    public void Dispose()
    {
        _faults.Dispose();
        _kit.Dispose();
    }

    [Fact]
    public async Task Device_installs_the_version_the_platform_expects_and_then_has_nothing_to_do()
    {
        var package = _kit.BuildPackage();
        var deploy = AgentTestKit.DeployFor(package, PackageUrl);
        _targetAnswers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new DeviceCommand(CommandTypes.Deploy, Guid.CreateVersion7(), DateTimeOffset.UtcNow, deploy, null, null), AgentJsonContext.Default.DeviceCommand),
        });
        _targetAnswers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NoContent));
        var (poller, executor) = Create(package.Bytes);
        using (executor)
        {
            Assert.True(await poller.CheckOnceAsync(CancellationToken.None));
            Assert.Equal(package.Manifest.VersionId, _kit.State.CurrentVersionId);
            Assert.Equal(ProgressStatus.Healthy, _reporter.Last);
            Assert.All(_reporter.Reports, r => Assert.Equal((deploy.CampaignId, deploy.TargetId), (r.CampaignId, r.TargetId)));

            Assert.False(await poller.CheckOnceAsync(CancellationToken.None));
            Assert.Equal(2, _targetCalls);

            // Without a model the device says so, and the platform can send the version of its last rollout again; with one it only asks.
            Assert.Equal(["?running=none", string.Empty], _targetQueries);
        }
    }

    [Fact]
    public async Task Platform_without_the_target_endpoint_or_out_of_reach_changes_nothing()
    {
        _targetAnswers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not here") });
        _targetAnswers.Enqueue(() => throw new HttpRequestException("No route to host (test)."));
        var (poller, executor) = Create([]);
        using (executor)
        {
            Assert.False(await poller.CheckOnceAsync(CancellationToken.None));
            Assert.False(await poller.CheckOnceAsync(CancellationToken.None));
            Assert.Null(_kit.State.CurrentVersionId);
            Assert.Empty(_reporter.Reports);
        }
    }

    private (TargetPoller Poller, DeploymentExecutor Executor) Create(byte[] packageBytes)
    {
        var handler = new FakeHttpHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/agent/target")
            {
                _targetCalls++;
                _targetQueries.Add(request.RequestUri.Query);
                return _targetAnswers.Dequeue()();
            }

            return request.RequestUri.AbsoluteUri == PackageUrl
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(packageBytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no such path") };
        });
        var certStore = new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance);
        var api = new PlatformApiClient(_kit.OptionsWrapper, certStore, NullLogger<PlatformApiClient>.Instance, handler);
        var downloader = new PackageDownloader(_kit.OptionsWrapper, api, NullLogger<PackageDownloader>.Instance);
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        var health = new HealthChecker(() => new OnnxInProcessRuntime(), NullLogger<HealthChecker>.Instance);
        var executor = new DeploymentExecutor(_kit.OptionsWrapper, downloader, store, health, _reporter, _kit.State, NullLogger<DeploymentExecutor>.Instance);
        return (new TargetPoller(api, executor, _kit.State, _faults, _kit.OptionsWrapper, NullLogger<TargetPoller>.Instance), executor);
    }
}
