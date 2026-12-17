using System.IO.Compression;
using System.Security.Cryptography;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Packaging;
using EdgeAI.Shared.Security;

namespace EdgeAI.Application.Tests;

/// <summary>Package format and signature rules shared by the platform and the edge agent.</summary>
public class PackageSecurityTests
{
    private static readonly ECDsa Key = EcdsaP256.GenerateKey();
    private static readonly string PublicPem = EcdsaP256.ExportPublicKeyPem(Key);
    private const string KeyId = "test-key:v1";

    private static (byte[] Package, byte[] ManifestBytes) BuildSignedPackage(Dictionary<string, byte[]>? files = null, ECDsa? signWith = null, string keyId = KeyId)
    {
        files ??= new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["model/model.onnx"] = SyntheticModels.Onnx(),
            ["samples/health-input.json"] = "{\"input\":{\"shape\":[1,16],\"data\":[]}}"u8.ToArray(),
        };
        var manifest = new PackageManifest("1.0", Guid.CreateVersion7(), Guid.CreateVersion7(), "vibration-anomaly-ae", Guid.CreateVersion7(), "1.0.0", "ONNX",
            files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new ManifestFile(f.Key, Sha256Hex.Compute(f.Value), f.Value.Length)).ToList(),
            [new TensorSpec("input", "float32", [-1, 16])], [new TensorSpec("out", "float32", [-1, 1])], ["GATEWAY_X64"],
            new RuntimeRequirements("1.17", null, 2), new HealthCheckSpec("samples/health-input.json", [1, 1], 2000), null, DateTimeOffset.UnixEpoch, "tests");
        var manifestBytes = ManifestSerializer.Serialize(manifest);

        using var unsigned = new MemoryStream();
        PackageWriter.Write(unsigned, manifestBytes, files);
        unsigned.Position = 0;
        var der = EcdsaP256.Sign(signWith ?? Key, manifestBytes);
        using var signed = new MemoryStream();
        PackageWriter.AddSignature(unsigned, signed, der, new SignatureInfo(keyId, SignatureInfo.EcdsaP256Sha256, Convert.ToBase64String(der), DateTimeOffset.UnixEpoch, "tests"));
        return (signed.ToArray(), manifestBytes);
    }

    private static PackageVerificationResult Verify(byte[] package) =>
        PackageVerifier.Verify(new MemoryStream(package), id => id == KeyId ? PublicPem : null);

    [Fact]
    public void Signed_untampered_package_verifies()
    {
        var (package, _) = BuildSignedPackage();
        var result = Verify(package);
        Assert.True(result.IsValid, result.Summary);
        Assert.NotNull(result.Manifest);
        Assert.Equal(KeyId, result.Signature!.KeyId);
        Assert.Contains(result.Checks, c => c.Name == "file:model/model.onnx" && c.Passed);
    }

    [Fact]
    public void Packaging_is_deterministic()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["model/model.onnx"] = SyntheticModels.Onnx() };
        var manifestBytes = "{\"a\":1}"u8.ToArray();
        using var a = new MemoryStream();
        using var b = new MemoryStream();
        PackageWriter.Write(a, manifestBytes, files);
        PackageWriter.Write(b, manifestBytes, files);
        Assert.Equal(a.ToArray(), b.ToArray());
    }

    [Fact]
    public void Unsigned_package_is_rejected()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["model/model.onnx"] = SyntheticModels.Onnx() };
        var manifest = new PackageManifest("1.0", Guid.NewGuid(), Guid.NewGuid(), "m", Guid.NewGuid(), "1.0.0", "ONNX",
            [new ManifestFile("model/model.onnx", Sha256Hex.Compute(files["model/model.onnx"]), files["model/model.onnx"].Length)],
            [], [], [], new RuntimeRequirements(null, null, 1), new HealthCheckSpec("x", [1], 1), null, DateTimeOffset.UnixEpoch, "t");
        using var unsigned = new MemoryStream();
        PackageWriter.Write(unsigned, ManifestSerializer.Serialize(manifest), files);

        var result = Verify(unsigned.ToArray());
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "signature" && !c.Passed && c.Detail.Contains("not signed", StringComparison.Ordinal));
    }

    [Fact]
    public void Tampered_model_file_fails_hash_check_even_though_signature_is_valid()
    {
        var (package, _) = BuildSignedPackage();
        var tampered = Rewrite(package, "model/model.onnx", content => { content[^1] ^= 0xFF; return content; });

        var result = Verify(tampered);
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "signature" && c.Passed);
        Assert.Contains(result.Checks, c => c.Name == "file:model/model.onnx" && !c.Passed);
    }

    [Fact]
    public void Tampered_manifest_fails_signature_check()
    {
        var (package, _) = BuildSignedPackage();
        var tampered = Rewrite(package, PackageManifest.ManifestFileName, content =>
            System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(content).Replace("\"GATEWAY_X64\"", "\"GATEWAY_ARM64\"", StringComparison.Ordinal)));

        var result = Verify(tampered);
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "signature" && !c.Passed);
    }

    [Fact]
    public void Signature_from_an_untrusted_key_is_rejected()
    {
        using var rogue = EcdsaP256.GenerateKey();
        var (package, _) = BuildSignedPackage(signWith: rogue);
        var result = Verify(package);
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "signature" && !c.Passed && c.Detail.Contains("does not match", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_key_id_is_rejected()
    {
        var (package, _) = BuildSignedPackage(keyId: "someone-else:v9");
        var result = Verify(package);
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "signature" && !c.Passed && c.Detail.Contains("not trusted", StringComparison.Ordinal));
    }

    [Fact]
    public void Extra_file_smuggled_into_package_is_rejected()
    {
        var (package, _) = BuildSignedPackage();
        var withExtra = AddEntry(package, "model/extra.so", [1, 2, 3]);
        var result = Verify(withExtra);
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "extra-files" && !c.Passed);
    }

    [Fact]
    public void Garbage_is_not_a_package()
    {
        var result = PackageVerifier.Verify(new MemoryStream([1, 2, 3, 4]), _ => PublicPem);
        Assert.False(result.IsValid);
        Assert.Contains(result.Checks, c => c.Name == "archive" && !c.Passed);
    }

    [Fact]
    public void Signature_is_der_encoded_ecdsa_over_sha256_as_cosign_expects()
    {
        // cosign sign-blob --key produces an ASN.1 DER ECDSA signature over SHA-256 of the blob and verify-blob accepts the same.
        var data = "manifest"u8.ToArray();
        var der = EcdsaP256.Sign(Key, data);
        Assert.Equal(0x30, der[0]); // SEQUENCE
        Assert.InRange(der.Length, 68, 72);

        // Independent verification path: a fresh ECDsa instance from the PEM, as cosign would load the public key.
        using var independent = ECDsa.Create();
        independent.ImportFromPem(PublicPem);
        Assert.True(independent.VerifyData(data, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Assert.True(EcdsaP256.Verify(PublicPem, data, der));
        Assert.False(EcdsaP256.Verify(PublicPem, "manifest2"u8.ToArray(), der));
    }

    [Fact]
    public void Manifest_sig_entry_is_base64_der_so_cosign_verify_blob_can_consume_it()
    {
        var (package, manifestBytes) = BuildSignedPackage();
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var sig = new StreamReader(zip.GetEntry(PackageManifest.SignatureFileName)!.Open());
        var der = Convert.FromBase64String(sig.ReadToEnd().Trim());
        Assert.True(EcdsaP256.Verify(PublicPem, manifestBytes, der));
    }

    [Fact]
    public void Invalid_pem_never_verifies()
    {
        Assert.False(EcdsaP256.Verify("-----BEGIN PUBLIC KEY-----\nnope\n-----END PUBLIC KEY-----", [1], [2]));
    }

    private static byte[] Rewrite(byte[] package, string entryName, Func<byte[], byte[]> change)
    {
        using var output = new MemoryStream();
        using (var input = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                using var ms = new MemoryStream();
                using (var s = entry.Open())
                {
                    s.CopyTo(ms);
                }

                var content = entry.FullName == entryName ? change(ms.ToArray()) : ms.ToArray();
                using var target = zip.CreateEntry(entry.FullName).Open();
                target.Write(content);
            }
        }

        return output.ToArray();
    }

    private static byte[] AddEntry(byte[] package, string entryName, byte[] content)
    {
        using var ms = new MemoryStream();
        ms.Write(package);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var target = zip.CreateEntry(entryName).Open();
            target.Write(content);
        }

        return ms.ToArray();
    }
}
