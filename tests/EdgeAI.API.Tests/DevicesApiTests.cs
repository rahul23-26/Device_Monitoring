using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Models;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Messaging;
using EdgeAI.Infrastructure.Security;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EdgeAI.API.Tests;

[Collection(ApiCollection.Name)]
public sealed class DevicesApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    // ------------------------------------------------------------------ enrolment

    [DatabaseFact]
    public async Task Register_with_one_time_token_issues_certificate_and_bootstrap_data()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var group = await CreateGroupAsync(admin);
        var token = await DeviceEnroller.CreateTokenAsync(admin, SyntheticModels.GatewayX64ClassId, group.Id, description: "line 1 gateways");
        Assert.StartsWith("eat_", token.Token, StringComparison.Ordinal);
        Assert.Equal(EnrollmentTokenState.Active, token.Details.State);

        using var anonymous = _factory.CreateClient();
        var code = DeviceEnroller.UniqueCode();
        using var device = await DeviceEnroller.RegisterAsync(anonymous, token.Token, code);

        // Certificate: CN = device code, chains to the CA chain returned alongside it.
        Assert.Equal(code, LocalCertificateAuthority.GetCommonName(device.Certificate.SubjectName));
        var caChain = new X509Certificate2Collection();
        caChain.ImportFromPem(device.Response.CaChainPem);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(caChain);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        Assert.True(chain.Build(device.Certificate), string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation)));
        Assert.True(device.Response.CertificateExpiresAt > DateTimeOffset.UtcNow.AddDays(80));

        // Bootstrap data: endpoints, pinned signing key(s), default configuration.
        Assert.Equal("mqtt.test.local", device.Response.Endpoints.MqttHost);
        Assert.StartsWith("http", device.Response.Endpoints.ApiBaseUrl, StringComparison.Ordinal);
        Assert.Contains(device.Response.SigningKeys, k => k.KeyId == "test-signing-v1" && k.PublicKeyPem.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal));
        Assert.Equal(AgentConfiguration.Default, device.Response.Configuration);

        // Inventory: class, group from the token, hardware facts, certificate.
        var detail = (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{device.DeviceId}", ApiFactory.Json))!;
        Assert.Equal("GATEWAY_X64", detail.DeviceClassCode);
        Assert.Equal(DeviceStatus.Provisioning, detail.Status); // certificate issued, no heartbeat yet
        Assert.Contains(detail.Groups, g => g.Id == group.Id);
        Assert.Equal("x86_64", detail.HardwareInfo.GetProperty("architecture").GetString());
        Assert.NotNull(detail.Certificate);
        Assert.Equal(CertificateStatus.Active, detail.Certificate!.Status);
        Assert.Equal(Convert.ToHexStringLower(device.Certificate.GetCertHash(HashAlgorithmName.SHA256)), detail.Certificate.ThumbprintSha256);

        // The token is single-use.
        var again = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(token.Token, DeviceEnroller.UniqueCode(), DeviceEnroller.CreateCsr("other", device.Key)), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        var tokens = (await admin.GetFromJsonAsync<PagedResult<EnrollmentTokenDto>>("/api/devices/enrollment-tokens?state=Used&pageSize=200", ApiFactory.Json))!;
        var used = Assert.Single(tokens.Items, t => t.Id == token.Id);
        Assert.Equal(EnrollmentTokenState.Used, used.State);
        Assert.Equal(device.DeviceId, used.UsedByDeviceId);

        // Re-enrolling the same device code while its certificate is active is refused.
        var token2 = await DeviceEnroller.CreateTokenAsync(admin, SyntheticModels.GatewayX64ClassId);
        var duplicate = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(token2.Token, code, device.CreateCsr()), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [DatabaseFact]
    public async Task Register_rejects_unknown_revoked_expired_tokens_class_mismatch_and_bad_csr()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var anonymous = _factory.CreateClient();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = DeviceEnroller.CreateCsr("gw-reject", key);

        var unknown = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest("eat_not-a-real-token", "gw-reject", csr), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        var revoked = await DeviceEnroller.CreateTokenAsync(admin, SyntheticModels.GatewayX64ClassId);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/devices/enrollment-tokens/{revoked.Id}")).StatusCode);
        var afterRevoke = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(revoked.Token, "gw-reject", csr), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);

        var expired = await DeviceEnroller.CreateTokenAsync(admin, SyntheticModels.GatewayX64ClassId, ttlHours: 1);
        await using (var ctx = db.CreateContext())
        {
            await ctx.DeviceEnrollmentTokens.Where(t => t.Id == expired.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var afterExpiry = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(expired.Token, "gw-reject", csr), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, afterExpiry.StatusCode);
        var listed = (await admin.GetFromJsonAsync<PagedResult<EnrollmentTokenDto>>("/api/devices/enrollment-tokens?state=Expired&pageSize=200", ApiFactory.Json))!;
        Assert.Contains(listed.Items, t => t.Id == expired.Id);

        var armToken = await DeviceEnroller.CreateTokenAsync(admin, SyntheticModels.GatewayArm64ClassId);
        var wrongClass = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(armToken.Token, "gw-reject", csr, "GATEWAY_X64"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, wrongClass.StatusCode);

        var badCsr = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(armToken.Token, "gw-other", csr, "GATEWAY_ARM64"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badCsr.StatusCode);
        // A rejected CSR must not consume the token.
        var stillActive = (await admin.GetFromJsonAsync<PagedResult<EnrollmentTokenDto>>("/api/devices/enrollment-tokens?state=Active&pageSize=200", ApiFactory.Json))!;
        Assert.Contains(stillActive.Items, t => t.Id == armToken.Id);

        var invalid = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(armToken.Token, "bad code!", csr, "GATEWAY_ARM64"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    // ------------------------------------------------------------------ mTLS

    [DatabaseFact]
    public async Task Device_certificate_authenticates_agent_endpoints_and_nothing_else()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);

        var me = (await agent.GetFromJsonAsync<AgentMeResponse>("/api/agent/me", ApiFactory.Json))!;
        Assert.Equal(device.DeviceId, me.DeviceId);
        Assert.Equal(device.DeviceCode, me.DeviceCode);
        Assert.Null(me.ExpectedModelVersionId);
        Assert.Contains(me.SigningKeys, k => k.KeyId == "test-signing-v1");

        // No certificate -> 401 with a challenge; a user token is not a device identity either.
        using var anonymous = _factory.CreateClient();
        var noCert = await anonymous.GetAsync("/api/agent/me");
        Assert.Equal(HttpStatusCode.Unauthorized, noCert.StatusCode);
        Assert.Contains("ClientCertificate", noCert.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/agent/me")).StatusCode);

        // A device certificate opens no console endpoint.
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync($"/api/devices/{device.DeviceId}")).StatusCode);

        // A certificate from another CA (self-signed with the same CN) is refused.
        using var rogueKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rogue = new CertificateRequest($"CN={device.DeviceCode}", rogueKey, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var rogueClient = DeviceEnroller.ClientWithCertificate(_factory, rogue);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rogueClient.GetAsync("/api/agent/me")).StatusCode);

        // Heartbeat marks the device Online and feeds the health view.
        var hb = await agent.PostAsJsonAsync("/api/agent/heartbeat", new Heartbeat("0.1.0-test", 120, null, 0, DateTimeOffset.UtcNow), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, hb.StatusCode);
        var health = (await admin.GetFromJsonAsync<DeviceHealthDto>($"/api/devices/{device.DeviceId}/health", ApiFactory.Json))!;
        Assert.Equal(DeviceStatus.Online, health.Status);
        Assert.True(health.Online);
        Assert.NotNull(health.LastSeenAt);
        Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/ping")).StatusCode);

        // Revocation by an operator cuts access immediately with 403 (not 401: the device must not retry).
        var revoke = await admin.PostAsJsonAsync($"/api/devices/{device.DeviceId}/certificates/revoke", new RevokeCertificateRequest("key suspected compromised"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/agent/me")).StatusCode);
        var certs = (await admin.GetFromJsonAsync<IReadOnlyList<DeviceCertificateDto>>($"/api/devices/{device.DeviceId}/certificates", ApiFactory.Json))!;
        var revokedCert = Assert.Single(certs);
        Assert.Equal(CertificateStatus.Revoked, revokedCert.Status);
        Assert.Equal("key suspected compromised", revokedCert.RevocationReason);

        // After revocation the device may re-enrol under the same code with a fresh token.
        var token = await DeviceEnroller.CreateTokenAsync(admin, SyntheticModels.GatewayX64ClassId);
        using var reenrolled = await DeviceEnroller.RegisterAsync(anonymous, token.Token, device.DeviceCode);
        Assert.Equal(device.DeviceId, reenrolled.DeviceId);
        using var agent2 = DeviceEnroller.DeviceClient(_factory, reenrolled);
        Assert.Equal(HttpStatusCode.OK, (await agent2.GetAsync("/api/agent/me")).StatusCode);
    }

    [DatabaseFact]
    public async Task Device_renews_its_own_certificate_and_decommission_removes_access()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayArm64ClassId);
        using var other = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayArm64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);

        // Only the device itself may renew its certificate.
        var foreign = await agent.PostAsJsonAsync($"/api/devices/{other.DeviceId}/certificates/renew", new RenewCertificateRequest(other.CreateCsr()), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);

        var renew = await agent.PostAsJsonAsync($"/api/devices/{device.DeviceId}/certificates/renew", new RenewCertificateRequest(device.CreateCsr()), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, renew.StatusCode);
        var renewed = (await renew.Content.ReadFromJsonAsync<RenewedCertificateDto>(ApiFactory.Json))!;
        var oldHeader = device.CertificateHeader;
        device.ReplaceCertificate(renewed.CertificatePem);
        Assert.NotEqual(oldHeader, device.CertificateHeader);

        using var renewedAgent = DeviceEnroller.DeviceClient(_factory, device);
        Assert.Equal(HttpStatusCode.OK, (await renewedAgent.GetAsync("/api/agent/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/agent/me")).StatusCode); // previous certificate valid until expiry
        var certs = (await admin.GetFromJsonAsync<IReadOnlyList<DeviceCertificateDto>>($"/api/devices/{device.DeviceId}/certificates", ApiFactory.Json))!;
        Assert.Equal(2, certs.Count);
        Assert.All(certs, c => Assert.Equal(CertificateStatus.Active, c.Status));

        // Decommission: certificates revoked, both refused; the device stays with its history but leaves every list.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/devices/{device.DeviceId}")).StatusCode);
        var gone = (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{device.DeviceId}", ApiFactory.Json))!;
        Assert.Equal(DeviceStatus.Decommissioned, gone.Status);
        Assert.NotNull(gone.DecommissionedAt);
        Assert.Equal(0, (await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?search={device.DeviceCode}", ApiFactory.Json))!.TotalCount);
        Assert.Equal(device.DeviceId, Assert.Single((await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?search={device.DeviceCode}&status=Decommissioned", ApiFactory.Json))!.Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/devices/{device.DeviceId}", new UpdateDeviceRequest("x", null), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await renewedAgent.GetAsync("/api/agent/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/agent/me")).StatusCode);
    }

    [DatabaseFact]
    public async Task Lifecycle_runs_from_registered_through_provisioning_to_online_and_back_from_decommissioned()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var anonymous = _factory.CreateClient();
        var code = DeviceEnroller.UniqueCode("life");
        var project = "Line-" + code[^6..];

        // 1. The administrator creates the device: Registered, not online, a key for this code only.
        var create = await admin.PostAsJsonAsync("/api/devices", new CreateDeviceRequest(code, "Press 7", SyntheticModels.GatewayX64ClassId, null, "Hall B", project), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = (await create.Content.ReadFromJsonAsync<DeviceRegistrationDto>(ApiFactory.Json))!;
        Assert.Equal((DeviceStatus.Registered, project, (DateTimeOffset?)null), (created.Device.Status, created.Device.Project, created.Device.LastSeenAt));
        Assert.Null(created.Device.Certificate);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync($"/api/devices/{created.Device.Id}/status", new SetDeviceStatusRequest(true, "x"), ApiFactory.Json)).StatusCode);
        var listed = (await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?project={project}", ApiFactory.Json))!;
        Assert.Equal(created.Device.Id, Assert.Single(listed.Items).Id);
        // The key never appears again: neither in the device nor in the key list.
        Assert.DoesNotContain(created.Enrollment.Token, await (await admin.GetAsync($"/api/devices/{created.Device.Id}")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(created.Enrollment.Token, await (await admin.GetAsync("/api/devices/enrollment-tokens")).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // A second request for the same code hands out a new key and voids the first.
        var again = (await (await admin.PostAsJsonAsync("/api/devices", new CreateDeviceRequest(code, "Press 7", SyntheticModels.GatewayX64ClassId, null, null, null), ApiFactory.Json)).Content.ReadFromJsonAsync<DeviceRegistrationDto>(ApiFactory.Json))!;
        Assert.Equal(created.Device.Id, again.Device.Id);
        Assert.Equal(project, again.Device.Project);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = DeviceEnroller.CreateCsr(code, key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(created.Enrollment.Token, code, csr), ApiFactory.Json)).StatusCode);

        // The key works only for its own device code.
        var otherCode = DeviceEnroller.UniqueCode("thief");
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(again.Enrollment.Token, otherCode, DeviceEnroller.CreateCsr(otherCode, key)), ApiFactory.Json)).StatusCode);

        // 2. The agent registers: Provisioning, with its host name; still not online.
        var register = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(again.Enrollment.Token, code, csr) with { Hostname = "press7-gw" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);
        var response = (await register.Content.ReadFromJsonAsync<RegisterDeviceResponse>(ApiFactory.Json))!;
        Assert.Equal(created.Device.Id, response.DeviceId);
        var provisioning = (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{created.Device.Id}", ApiFactory.Json))!;
        Assert.Equal((DeviceStatus.Provisioning, "press7-gw"), (provisioning.Status, provisioning.Hostname));
        Assert.Equal(created.Device.Id, Assert.Single((await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>("/api/devices?search=press7-gw", ApiFactory.Json))!.Items).Id);

        // 3. First heartbeat: Online.
        using var device = new EnrolledDevice(code, ECDsa.Create(key.ExportParameters(true)), response);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        Assert.Equal(HttpStatusCode.NoContent, (await agent.PostAsJsonAsync("/api/agent/heartbeat", new Heartbeat("0.1.0-test", 5, null, 0, DateTimeOffset.UtcNow), ApiFactory.Json)).StatusCode);
        Assert.Equal(DeviceStatus.Online, (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{created.Device.Id}", ApiFactory.Json))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/devices", new CreateDeviceRequest(code, "Copy", SyntheticModels.GatewayX64ClassId, null, null, null), ApiFactory.Json)).StatusCode);

        // 4. Decommissioned, then registered again: the same device comes back through Registered and Provisioning.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/devices/{created.Device.Id}")).StatusCode);
        var back = (await (await admin.PostAsJsonAsync("/api/devices", new CreateDeviceRequest(code, "Press 7 (new board)", SyntheticModels.GatewayX64ClassId, null, null, null), ApiFactory.Json)).Content.ReadFromJsonAsync<DeviceRegistrationDto>(ApiFactory.Json))!;
        Assert.Equal((created.Device.Id, DeviceStatus.Registered, (DateTimeOffset?)null), (back.Device.Id, back.Device.Status, back.Device.DecommissionedAt));
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var reRegister = await anonymous.PostAsJsonAsync("/api/devices/register", DeviceEnroller.RegisterRequest(back.Enrollment.Token, code, DeviceEnroller.CreateCsr(code, newKey)), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, reRegister.StatusCode);
        Assert.Equal(DeviceStatus.Provisioning, (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{created.Device.Id}", ApiFactory.Json))!.Status);
    }

    // ------------------------------------------------------------------ inventory, groups, configuration

    [DatabaseFact]
    public async Task Inventory_filters_groups_configuration_push_and_maintenance()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var prefix = DeviceEnroller.UniqueCode("inv");
        using var x64 = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId, prefix + "-a");
        using var arm = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayArm64ClassId, prefix + "-b");
        var updated = await admin.PutAsJsonAsync($"/api/devices/{x64.DeviceId}", new UpdateDeviceRequest("Press line gateway", "Plant A / Line 1"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var group = await CreateGroupAsync(admin);
        var add = await admin.PostAsJsonAsync($"/api/device-groups/{group.Id}/devices", new AddGroupDevicesRequest([x64.DeviceId, arm.DeviceId]), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        var withMembers = (await add.Content.ReadFromJsonAsync<DeviceGroupDto>(ApiFactory.Json))!;
        Assert.Equal(2, withMembers.DeviceCount);
        Assert.Equal(2, withMembers.StatusBreakdown["Provisioning"]);

        var byGroup = (await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?groupId={group.Id}", ApiFactory.Json))!;
        Assert.Equal(2, byGroup.TotalCount);
        var byClass = (await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?groupId={group.Id}&classId={SyntheticModels.GatewayArm64ClassId}", ApiFactory.Json))!;
        Assert.Equal(arm.DeviceId, Assert.Single(byClass.Items).Id);
        var bySearch = (await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?search={prefix}-a", ApiFactory.Json))!;
        Assert.Equal(x64.DeviceId, Assert.Single(bySearch.Items).Id);
        var byLocation = (await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?groupId={group.Id}&location=line 1", ApiFactory.Json))!;
        Assert.Equal(x64.DeviceId, Assert.Single(byLocation.Items).Id);
        Assert.Contains(Assert.Single(byLocation.Items).Groups, g => g.Id == group.Id);

        var classes = (await admin.GetFromJsonAsync<IReadOnlyList<DeviceClassDto>>("/api/device-classes", ApiFactory.Json))!;
        Assert.Contains(classes, c => c.Code == "GATEWAY_X64" && c.DeviceCount >= 1);
        Assert.Contains(classes, c => c.Code == "GATEWAY_X64" && c.SupportsLocalPythonRuntime && c.SupportedFormats.Contains(ModelFormat.Tflite));
        Assert.Contains(classes, c => c.Code == "GATEWAY_ARM64" && !c.SupportsLocalPythonRuntime && c.DeviceCount >= 1);

        // Configuration push: stored, visible to the agent, and sent as a Config command.
        var config = AgentConfiguration.Default with { WindowSeconds = 30, AnomalyThreshold = 2.5, SensorSource = "mqtt", Simulation = new SimulationSwitches(false, false, 0.1, 0, 0.05) };
        var push = await admin.PutAsJsonAsync($"/api/devices/{x64.DeviceId}/configuration", config, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, push.StatusCode);
        var pushed = (await push.Content.ReadFromJsonAsync<DeviceConfigurationResultDto>(ApiFactory.Json))!;
        using (var agent = DeviceEnroller.DeviceClient(_factory, x64))
        {
            var me = (await agent.GetFromJsonAsync<AgentMeResponse>("/api/agent/me", ApiFactory.Json))!;
            Assert.Equal(config, me.Configuration);
        }

        var publisher = _factory.Services.GetRequiredService<InMemoryCommandPublisher>();
        var command = Assert.Single(publisher.ForDevice(x64.DeviceId), c => c.Command.CommandId == pushed.CommandId);
        Assert.Equal(CommandTypes.Config, command.Command.Type);
        Assert.Equal(config, command.Command.Config);

        var invalid = await admin.PutAsJsonAsync($"/api/devices/{x64.DeviceId}/configuration", config with { WindowSeconds = 0, SensorSource = "serial" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        // Maintenance is sticky across heartbeats until cleared.
        var maintenance = await admin.PutAsJsonAsync($"/api/devices/{x64.DeviceId}/status", new SetDeviceStatusRequest(true, "firmware swap"), ApiFactory.Json);
        Assert.Equal(DeviceStatus.Maintenance, (await maintenance.Content.ReadFromJsonAsync<DeviceDetailDto>(ApiFactory.Json))!.Status);
        using (var agent = DeviceEnroller.DeviceClient(_factory, x64))
        {
            await agent.PostAsJsonAsync("/api/agent/heartbeat", new Heartbeat("0.1.0-test", 5, null, 0, DateTimeOffset.UtcNow), ApiFactory.Json);
        }

        Assert.Equal(DeviceStatus.Maintenance, (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{x64.DeviceId}", ApiFactory.Json))!.Status);
        var cleared = await admin.PutAsJsonAsync($"/api/devices/{x64.DeviceId}/status", new SetDeviceStatusRequest(false, null), ApiFactory.Json);
        Assert.Equal(DeviceStatus.Online, (await cleared.Content.ReadFromJsonAsync<DeviceDetailDto>(ApiFactory.Json))!.Status);

        // Group membership and deletion.
        var removed = await admin.DeleteAsync($"/api/device-groups/{group.Id}/devices/{arm.DeviceId}");
        Assert.Equal(1, (await removed.Content.ReadFromJsonAsync<DeviceGroupDto>(ApiFactory.Json))!.DeviceCount);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/device-groups", new CreateDeviceGroupRequest(group.Name, null), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/device-groups/{group.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/device-groups/{group.Id}")).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{x64.DeviceId}", ApiFactory.Json))!.Groups);
    }

    [DatabaseFact]
    public async Task Presence_sweep_marks_stale_devices_offline()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using (var agent = DeviceEnroller.DeviceClient(_factory, device))
        {
            await agent.PostAsJsonAsync("/api/agent/heartbeat", new Heartbeat("0.1.0-test", 5, null, 0, DateTimeOffset.UtcNow), ApiFactory.Json);
        }

        Assert.Equal(DeviceStatus.Online, (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{device.DeviceId}", ApiFactory.Json))!.Status);

        await using (var ctx = db.CreateContext())
        {
            await ctx.Devices.Where(d => d.Id == device.DeviceId).ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, DateTimeOffset.UtcNow.AddMinutes(-10)));
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var changed = await scope.ServiceProvider.GetRequiredService<IPresenceService>().SweepOfflineAsync(CancellationToken.None);
            Assert.True(changed >= 1);
        }

        var health = (await admin.GetFromJsonAsync<DeviceHealthDto>($"/api/devices/{device.DeviceId}/health", ApiFactory.Json))!;
        Assert.Equal(DeviceStatus.Offline, health.Status);
        Assert.False(health.Online);
    }

    // ------------------------------------------------------------------ deployments (target progress, package download)

    [DatabaseFact]
    public async Task Agent_reports_progress_and_downloads_only_packages_it_was_assigned()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var group = await CreateGroupAsync(admin);
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId, groupId: group.Id);
        using var bystander = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        var (modelId, version) = await ReleasedVersionAsync(admin);
        var packageId = version.CurrentPackage!.Id;

        // No target yet: the package is not downloadable, progress is refused.
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"/api/agent/packages/{packageId}/download")).StatusCode);

        Guid campaignId;
        Guid targetId;
        await using (var ctx = db.CreateContext())
        {
            var adminId = await ctx.Users.Where(u => u.Username == ApiFactory.AdminUser).Select(u => u.Id).SingleAsync();
            var campaign = new DeploymentCampaign { Name = "phase6-" + Guid.NewGuid().ToString("N")[..8], ModelVersionId = version.Id, Status = CampaignStatus.Canary, CreatedBy = adminId, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, StartedAt = DateTimeOffset.UtcNow };
            campaign.Groups.Add(new DeploymentCampaignGroup { DeviceGroupId = group.Id });
            var target = new DeploymentTarget { DeviceId = device.DeviceId, Wave = DeploymentWave.Canary, Status = TargetStatus.Notified, NotifiedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            campaign.Targets.Add(target);
            ctx.DeploymentCampaigns.Add(campaign);
            await ctx.SaveChangesAsync();
            campaignId = campaign.Id;
            targetId = target.Id;
        }

        // The group is now referenced by an active campaign and cannot be deleted.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/device-groups/{group.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/devices/{device.DeviceId}")).StatusCode);

        // The agent sees the expected version and can fetch the package; a bystander cannot.
        var me = (await agent.GetFromJsonAsync<AgentMeResponse>("/api/agent/me", ApiFactory.Json))!;
        Assert.Equal(version.Id, me.ExpectedModelVersionId);
        var link = (await agent.GetFromJsonAsync<DownloadLinkDto>($"/api/agent/packages/{packageId}/download", ApiFactory.Json))!;
        Assert.Equal(version.CurrentPackage.PackageSha256, link.Sha256);
        var bytes = await agent.GetByteArrayAsync(link.Url);
        Assert.Equal(link.Sha256, Sha256Hex.Compute(bytes));
        Assert.Equal(link.SizeBytes, bytes.Length);
        using (var bystanderClient = DeviceEnroller.DeviceClient(_factory, bystander))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await bystanderClient.GetAsync($"/api/agent/packages/{packageId}/download")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await bystanderClient.GetAsync(link.Url)).StatusCode);
            var foreign = await bystanderClient.PostAsJsonAsync($"/api/agent/deployments/{campaignId}/progress", new DeploymentProgress(campaignId, targetId, ProgressStatus.Downloading, null, null, null, null, DateTimeOffset.UtcNow), ApiFactory.Json);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        }

        // Progress: Downloading -> Installing -> Healthy. A stale 'Downloading' afterwards is ignored.
        foreach (var status in new[] { ProgressStatus.Downloading, ProgressStatus.Verifying, ProgressStatus.Installing })
        {
            var r = await agent.PostAsJsonAsync($"/api/agent/deployments/{campaignId}/progress", new DeploymentProgress(campaignId, targetId, status, null, null, null, null, DateTimeOffset.UtcNow), ApiFactory.Json);
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
        }

        var healthy = await agent.PostAsJsonAsync($"/api/agent/deployments/{campaignId}/progress", new DeploymentProgress(campaignId, targetId, ProgressStatus.Healthy, null, "health check ok", 12, version.Id, DateTimeOffset.UtcNow), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Accepted, healthy.StatusCode);
        var stale = await agent.PostAsJsonAsync($"/api/agent/deployments/{campaignId}/progress", new DeploymentProgress(campaignId, targetId, ProgressStatus.Downloading, null, null, null, null, DateTimeOffset.UtcNow), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Accepted, stale.StatusCode);

        var deployments = (await admin.GetFromJsonAsync<IReadOnlyList<DeviceDeploymentDto>>($"/api/devices/{device.DeviceId}/deployments", ApiFactory.Json))!;
        var entry = Assert.Single(deployments, d => d.CampaignId == campaignId);
        Assert.Equal(TargetStatus.Healthy, entry.Status);
        Assert.Equal(12, entry.HealthCheckLatencyMs);
        Assert.NotNull(entry.HealthyAt);
        Assert.Equal(1, await db.ScalarAsync<int>($"select attempt_count from deployment_targets where id = '{targetId}'"));
        Assert.Equal(4L, await db.ScalarAsync<long>($"select count(*) from deployment_history where target_id = '{targetId}'"));

        var detail = (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{device.DeviceId}", ApiFactory.Json))!;
        Assert.Equal(version.Id, detail.CurrentModelVersionId);
        Assert.Equal("1.0.0", detail.CurrentModelVersion);
        Assert.NotNull(detail.ActiveDeployment);
        Assert.Equal(campaignId, detail.ActiveDeployment!.CampaignId);

        var mismatch = await agent.PostAsJsonAsync($"/api/agent/deployments/{Guid.NewGuid()}/progress", new DeploymentProgress(campaignId, targetId, ProgressStatus.Failed, "x", "y", null, null, DateTimeOffset.UtcNow), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        _ = modelId;
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<DeviceGroupDto> CreateGroupAsync(HttpClient admin)
    {
        var response = await admin.PostAsJsonAsync("/api/device-groups", new CreateDeviceGroupRequest("grp-" + Guid.NewGuid().ToString("N")[..12], "test group"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DeviceGroupDto>(ApiFactory.Json))!;
    }

    private static async Task<(Guid ModelId, ModelVersionDto Version)> ReleasedVersionAsync(HttpClient admin)
    {
        var create = await admin.PostAsJsonAsync("/api/models", new CreateModelRequest("dev-" + Guid.NewGuid().ToString("N")[..12], "fleet test model", "anomaly-detection"), ApiFactory.Json);
        var model = (await create.Content.ReadFromJsonAsync<ModelDto>(ApiFactory.Json))!;

        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(SyntheticModels.Onnx(512));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "model.onnx");
        form.Add(new StringContent("1.0.0"), "version");
        form.Add(new StringContent(SyntheticModels.InputSpec), "inputSpec");
        form.Add(new StringContent(SyntheticModels.OutputSpec), "outputSpec");
        form.Add(new StringContent(SyntheticModels.BaselineStats), "baselineStats");
        form.Add(new StringContent(SyntheticModels.GatewayX64ClassId.ToString()), "targetDeviceClassIds");
        var upload = await admin.PostAsync($"/api/models/{model.Id}/versions", form);
        Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var version = (await upload.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!;

        Assert.True((await admin.PostAsync($"/api/models/{model.Id}/versions/{version.Id}/package", null)).IsSuccessStatusCode);
        Assert.True((await admin.PostAsJsonAsync($"/api/models/{model.Id}/sign", new VersionIdRequest(version.Id), ApiFactory.Json)).IsSuccessStatusCode);
        Assert.True((await admin.PostAsJsonAsync($"/api/models/{model.Id}/verify", new VersionIdRequest(version.Id), ApiFactory.Json)).IsSuccessStatusCode);
        var release = await admin.PostAsync($"/api/models/{model.Id}/versions/{version.Id}/release", null);
        Assert.True(release.IsSuccessStatusCode, await release.Content.ReadAsStringAsync());
        return (model.Id, (await release.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!);
    }
}
