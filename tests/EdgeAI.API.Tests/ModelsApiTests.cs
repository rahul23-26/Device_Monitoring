using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EdgeAI.Application.Models;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Packaging;
using EdgeAI.Shared.Security;

namespace EdgeAI.API.Tests;

[Collection(ApiCollection.Name)]
public sealed class ModelsApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    private static string UniqueName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(40, prefix.Length + 33)];

    private static async Task<ModelDto> CreateModelAsync(HttpClient client, string? name = null)
    {
        var response = await client.PostAsJsonAsync("/api/models", new CreateModelRequest(name ?? UniqueName("vib-ae"), "Vibration anomaly auto-encoder", "anomaly-detection"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ModelDto>(ApiFactory.Json))!;
    }

    private static MultipartFormDataContent UploadForm(byte[] file, string fileName, string version = "1.0.0", string? inputSpec = null, params Guid[] classIds)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", fileName);
        form.Add(new StringContent(version), "version");
        form.Add(new StringContent(inputSpec ?? SyntheticModels.InputSpec), "inputSpec");
        form.Add(new StringContent(SyntheticModels.OutputSpec), "outputSpec");
        form.Add(new StringContent(SyntheticModels.BaselineStats), "baselineStats");
        foreach (var id in classIds.Length == 0 ? [SyntheticModels.GatewayX64ClassId, SyntheticModels.GatewayArm64ClassId] : classIds)
        {
            form.Add(new StringContent(id.ToString()), "targetDeviceClassIds");
        }

        return form;
    }

    private static async Task<ModelVersionDto> UploadAsync(HttpClient client, Guid modelId, byte[]? file = null, string fileName = "model.onnx", string version = "1.0.0")
    {
        var response = await client.PostAsync($"/api/models/{modelId}/versions", UploadForm(file ?? SyntheticModels.Onnx(Random.Shared.Next(64, 4096)), fileName, version));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        return (await response.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!;
    }

    private static async Task<ModelVersionDto> PostVersionActionAsync(HttpClient client, string url, object? body = null)
    {
        var response = body is null ? await client.PostAsync(url, null) : await client.PostAsJsonAsync(url, body, ApiFactory.Json);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{url}: {response.StatusCode} {text}");
        return (await response.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!;
    }

    [DatabaseFact]
    public async Task Full_lifecycle_upload_package_sign_verify_release()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);

        var version = await UploadAsync(client, model.Id);
        Assert.Equal(ModelVersionStatus.Uploaded, version.Status);
        Assert.Equal(ModelFormat.Onnx, version.Format);
        Assert.Equal(2, version.TargetDeviceClasses.Count);
        Assert.True(version.HasBaselineStats);
        Assert.Equal(64, version.ChecksumSha256.Length);

        var packaged = await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/package");
        Assert.Equal(ModelVersionStatus.Packaged, packaged.Status);
        Assert.NotNull(packaged.CurrentPackage);
        Assert.Null(packaged.LatestSignature);

        // Manifest is served and carries the model file hash, target classes and baseline statistics.
        var manifestJson = await client.GetStringAsync($"/api/models/{model.Id}/versions/{version.Id}/manifest");
        var manifest = ManifestSerializer.Deserialize(System.Text.Encoding.UTF8.GetBytes(manifestJson));
        Assert.Equal(version.Id, manifest.VersionId);
        Assert.Contains(manifest.Files, f => f.Path == "model/model.onnx" && f.Sha256 == version.ChecksumSha256);
        Assert.Equal(["GATEWAY_ARM64", "GATEWAY_X64"], manifest.TargetDeviceClasses);
        Assert.NotNull(manifest.BaselineStats);

        // Release before signing is an invalid transition (409).
        var early = await client.PostAsync($"/api/models/{model.Id}/versions/{version.Id}/release", null);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);

        var signed = await PostVersionActionAsync(client, $"/api/models/{model.Id}/sign", new VersionIdRequest(version.Id));
        Assert.Equal(ModelVersionStatus.Signed, signed.Status);
        Assert.Equal("test-signing-v1", signed.LatestSignature!.KeyId);
        Assert.Equal(SignatureVerificationStatus.Pending, signed.LatestSignature.VerificationStatus);

        var verifyResponse = await client.PostAsJsonAsync($"/api/models/{model.Id}/verify", new VersionIdRequest(version.Id), ApiFactory.Json);
        var verification = (await verifyResponse.Content.ReadFromJsonAsync<VerificationResultDto>(ApiFactory.Json))!;
        Assert.True(verification.IsValid, string.Join("; ", verification.Checks.Where(c => !c.Passed).Select(c => c.Name + ": " + c.Detail)));
        Assert.Equal(ModelVersionStatus.Verified, verification.VersionStatus);

        var released = await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/release");
        Assert.Equal(ModelVersionStatus.Released, released.Status);
        Assert.NotNull(released.ReleasedAt);
        Assert.Equal(SignatureVerificationStatus.Verified, released.LatestSignature!.VerificationStatus);

        // The downloadable package verifies with the platform's published public key (what an agent will do).
        var link = (await client.GetFromJsonAsync<DownloadLinkDto>($"/api/models/{model.Id}/versions/{version.Id}/download", ApiFactory.Json))!;
        var packageBytes = await client.GetByteArrayAsync(link.Url);
        Assert.Equal(link.Sha256, Sha256Hex.Compute(packageBytes));
        var keys = (await client.GetFromJsonAsync<List<SigningKeyDto>>("/api/system/signing-keys", ApiFactory.Json))!;
        var result = PackageVerifier.Verify(new MemoryStream(packageBytes), id => keys.FirstOrDefault(k => k.KeyId == id)?.PublicKeyPem);
        Assert.True(result.IsValid, result.Summary);

        var deprecated = await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/deprecate");
        Assert.Equal(ModelVersionStatus.Deprecated, deprecated.Status);

        var list = (await client.GetFromJsonAsync<List<ModelVersionDto>>($"/api/models/{model.Id}/versions", ApiFactory.Json))!;
        Assert.Single(list);
    }

    [DatabaseFact]
    public async Task Tampered_package_in_storage_fails_verification_and_blocks_release()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);
        var version = await UploadAsync(client, model.Id);
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/package");
        var signed = await PostVersionActionAsync(client, $"/api/models/{model.Id}/sign", new VersionIdRequest(version.Id));

        // Attacker with storage access swaps the model inside the signed package.
        var packagePath = Directory.EnumerateFiles(Path.Combine(_factory.ScratchRoot, "storage", "packages"), $"{signed.CurrentPackage!.Id}.edgepkg", SearchOption.AllDirectories).Single();
        var tampered = new MemoryStream();
        using (var input = new ZipArchive(File.OpenRead(packagePath), ZipArchiveMode.Read))
        using (var output = new ZipArchive(tampered, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                using var src = entry.Open();
                using var dst = output.CreateEntry(entry.FullName).Open();
                if (entry.FullName == "model/model.onnx")
                {
                    dst.Write(SyntheticModels.Onnx(777));
                }
                else
                {
                    src.CopyTo(dst);
                }
            }
        }

        File.WriteAllBytes(packagePath, tampered.ToArray());

        var verifyResponse = await client.PostAsJsonAsync($"/api/models/{model.Id}/verify", new VersionIdRequest(version.Id), ApiFactory.Json);
        var verification = (await verifyResponse.Content.ReadFromJsonAsync<VerificationResultDto>(ApiFactory.Json))!;
        Assert.False(verification.IsValid);
        Assert.Contains(verification.Checks, c => c.Name == "package-sha256" && !c.Passed);
        Assert.Contains(verification.Checks, c => c.Name == "file:model/model.onnx" && !c.Passed);
        Assert.Equal(ModelVersionStatus.Signed, verification.VersionStatus);

        var release = await client.PostAsync($"/api/models/{model.Id}/versions/{version.Id}/release", null);
        Assert.Equal(HttpStatusCode.Conflict, release.StatusCode);

        var detail = (await client.GetFromJsonAsync<ModelVersionDto>($"/api/models/{model.Id}/versions/{version.Id}", ApiFactory.Json))!;
        Assert.Equal(SignatureVerificationStatus.Failed, detail.LatestSignature!.VerificationStatus);
    }

    [DatabaseFact]
    public async Task Upload_rejects_wrong_content_wrong_extension_and_duplicates()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);

        var script = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(System.Text.Encoding.UTF8.GetBytes("#!/bin/sh\necho pwned\n# padding padding padding"), "model.onnx"));
        Assert.Equal(HttpStatusCode.BadRequest, script.StatusCode);
        Assert.Contains("neither an ONNX", await script.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var exe = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(SyntheticModels.Onnx(), "model.exe"));
        Assert.Equal(HttpStatusCode.BadRequest, exe.StatusCode);
        Assert.Contains("not accepted", await exe.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var mismatch = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(SyntheticModels.Tflite(), "model.onnx"));
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);

        var badVersion = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(SyntheticModels.Onnx(), "model.onnx", version: "latest"));
        Assert.Equal(HttpStatusCode.BadRequest, badVersion.StatusCode);

        var badSpec = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(SyntheticModels.Onnx(), "model.onnx", inputSpec: "[{\"name\":\"x\",\"dtype\":\"quaternion\",\"shape\":[1]}]"));
        Assert.Equal(HttpStatusCode.BadRequest, badSpec.StatusCode);

        var unknownClass = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(SyntheticModels.Onnx(), "model.onnx", classIds: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, unknownClass.StatusCode);

        var file = SyntheticModels.Onnx(1234);
        await UploadAsync(client, model.Id, file, version: "1.0.0");
        var sameVersion = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(SyntheticModels.Onnx(999), "model.onnx", "1.0.0"));
        Assert.Equal(HttpStatusCode.Conflict, sameVersion.StatusCode);
        var sameFile = await client.PostAsync($"/api/models/{model.Id}/versions", UploadForm(file, "model.onnx", "1.0.1"));
        Assert.Equal(HttpStatusCode.Conflict, sameFile.StatusCode);
        Assert.Contains("identical file", await sameFile.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task Tflite_version_targets_only_classes_with_a_python_runtime()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);
        var version = await UploadAsync(client, model.Id, SyntheticModels.Tflite(512), "model.tflite", "1.0.0-tflite");
        Assert.Equal(ModelFormat.Tflite, version.Format);

        var compat = (await client.GetFromJsonAsync<CompatibilityDto>($"/api/models/{model.Id}/versions/{version.Id}/compatibility", ApiFactory.Json))!;
        var x64 = compat.DeviceClasses.Single(c => c.Code == "GATEWAY_X64");
        var arm = compat.DeviceClasses.Single(c => c.Code == "GATEWAY_ARM64");
        Assert.True(x64.IsCompatible);
        Assert.False(arm.IsCompatible);
        Assert.Contains("TFLITE", arm.Reason!.ToUpperInvariant(), StringComparison.Ordinal);
        Assert.NotNull(compat.Groups); // demo groups are seeded only by the demo profile (Phase 6+)
    }

    [DatabaseFact]
    public async Task Editing_specs_after_packaging_resets_to_uploaded_and_requires_repackaging()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);
        var version = await UploadAsync(client, model.Id);
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/package");
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/sign", new VersionIdRequest(version.Id));

        var update = new UpdateModelVersionRequest(SyntheticModels.InputSpec, SyntheticModels.OutputSpec, [SyntheticModels.GatewayX64ClassId], null, "x64 only");
        var response = await client.PutAsJsonAsync($"/api/models/{model.Id}/versions/{version.Id}", update, ApiFactory.Json);
        var updated = (await response.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!;
        Assert.Equal(ModelVersionStatus.Uploaded, updated.Status);
        Assert.Null(updated.CurrentPackage);
        Assert.Single(updated.TargetDeviceClasses);
        Assert.False(updated.HasBaselineStats);

        var sign = await client.PostAsJsonAsync($"/api/models/{model.Id}/sign", new VersionIdRequest(version.Id), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, sign.StatusCode);

        var repackaged = await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/package");
        Assert.Equal(ModelVersionStatus.Packaged, repackaged.Status);
        Assert.Equal(["GATEWAY_X64"], ManifestSerializer.Deserialize(System.Text.Encoding.UTF8.GetBytes(await client.GetStringAsync($"/api/models/{model.Id}/versions/{version.Id}/manifest"))).TargetDeviceClasses);
    }

    [DatabaseFact]
    public async Task Key_rotation_keeps_old_packages_verifiable()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);
        var v1 = await UploadAsync(client, model.Id, version: "1.0.0");
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{v1.Id}/package");
        var signedV1 = await PostVersionActionAsync(client, $"/api/models/{model.Id}/sign", new VersionIdRequest(v1.Id));

        var rotate = await client.PostAsync("/api/system/signing-keys/rotate", null);
        var newKey = (await rotate.Content.ReadFromJsonAsync<SigningKeyDto>(ApiFactory.Json))!;
        Assert.True(newKey.IsActive);
        Assert.NotEqual(signedV1.LatestSignature!.KeyId, newKey.KeyId);

        var keys = (await client.GetFromJsonAsync<List<SigningKeyDto>>("/api/system/signing-keys", ApiFactory.Json))!;
        Assert.Equal(2, keys.Count);
        Assert.Single(keys, k => k.IsActive);

        var verifyOld = await client.PostAsJsonAsync($"/api/models/{model.Id}/verify", new VersionIdRequest(v1.Id), ApiFactory.Json);
        Assert.True((await verifyOld.Content.ReadFromJsonAsync<VerificationResultDto>(ApiFactory.Json))!.IsValid);

        var v2 = await UploadAsync(client, model.Id, version: "1.1.0");
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{v2.Id}/package");
        var signedV2 = await PostVersionActionAsync(client, $"/api/models/{model.Id}/sign", new VersionIdRequest(v2.Id));
        Assert.Equal(newKey.KeyId, signedV2.LatestSignature!.KeyId);
    }

    [DatabaseFact]
    public async Task Revoked_version_cannot_be_verified_or_released()
    {
        var client = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(client);
        var version = await UploadAsync(client, model.Id);
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/package");
        await PostVersionActionAsync(client, $"/api/models/{model.Id}/sign", new VersionIdRequest(version.Id));
        var revoked = await PostVersionActionAsync(client, $"/api/models/{model.Id}/versions/{version.Id}/revoke", new EdgeAI.API.Controllers.RevokeVersionRequest("key compromise drill"));
        Assert.Equal(ModelVersionStatus.Revoked, revoked.Status);
        Assert.Equal(SignatureVerificationStatus.Failed, revoked.LatestSignature!.VerificationStatus);

        var verify = await client.PostAsJsonAsync($"/api/models/{model.Id}/verify", new VersionIdRequest(version.Id), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, verify.StatusCode);
        var release = await client.PostAsync($"/api/models/{model.Id}/versions/{version.Id}/release", null);
        Assert.Equal(HttpStatusCode.Conflict, release.StatusCode);
    }

    [DatabaseFact]
    public async Task Model_endpoints_require_permissions()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/models")).StatusCode);

        var admin = await _factory.CreateAuthenticatedClientAsync();
        var model = await CreateModelAsync(admin);
        var viewerPassword = "Viewer-Password-1234";
        var create = await admin.PostAsJsonAsync("/api/users", new EdgeAI.Application.Users.CreateUserRequest(UniqueName("viewer"), $"{Guid.NewGuid():N}@example.test", "Viewer", [EdgeAI.Shared.Constants.RoleNames.Viewer], viewerPassword), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var createdUser = (await create.Content.ReadFromJsonAsync<EdgeAI.Application.Users.CreatedUserDto>(ApiFactory.Json))!;

        var viewer = await _factory.CreateAuthenticatedClientAsync(createdUser.User.Username, viewerPassword);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/models/{model.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/models", new CreateModelRequest(UniqueName("x"), null, "t"), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/models/{model.Id}/sign", new VersionIdRequest(Guid.NewGuid()), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/system/signing-keys")).StatusCode);
    }
}
