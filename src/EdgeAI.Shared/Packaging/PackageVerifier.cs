using System.IO.Compression;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Security;

namespace EdgeAI.Shared.Packaging;

public sealed record VerificationCheck(string Name, bool Passed, string Detail);

public sealed record PackageVerificationResult(bool IsValid, IReadOnlyList<VerificationCheck> Checks, PackageManifest? Manifest, SignatureInfo? Signature)
{
    public string Summary => string.Join("; ", Checks.Where(c => !c.Passed).Select(c => $"{c.Name}: {c.Detail}"));
}

/// <summary>
/// Verifies an .edgepkg: signature over the exact manifest bytes with a trusted public key, then every file's
/// SHA-256 and size against the manifest, and no unexpected files. Shared by the platform (before release) and
/// the edge agent (before install), so both enforce exactly the same rules.
/// </summary>
public static class PackageVerifier
{
    public static PackageVerificationResult Verify(Stream package, Func<string, string?> trustedPublicKeyPemByKeyId)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(trustedPublicKeyPemByKeyId);

        var checks = new List<VerificationCheck>();
        PackageManifest? manifest = null;
        SignatureInfo? signature = null;

        ZipArchive zip;
        try
        {
            zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            checks.Add(new VerificationCheck("archive", false, "Not a valid package archive: " + ex.Message));
            return new PackageVerificationResult(false, checks, null, null);
        }

        using (zip)
        {
            var entries = zip.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);

            var manifestBytes = Read(entries, PackageManifest.ManifestFileName);
            if (manifestBytes is null)
            {
                checks.Add(new VerificationCheck("manifest", false, "manifest.json is missing."));
                return new PackageVerificationResult(false, checks, null, null);
            }

            try
            {
                manifest = ManifestSerializer.Deserialize(manifestBytes);
                checks.Add(new VerificationCheck("manifest", true, $"schema {manifest.SchemaVersion}, {manifest.Files.Count} file(s)"));
            }
            catch (System.Text.Json.JsonException ex)
            {
                checks.Add(new VerificationCheck("manifest", false, "manifest.json is not valid: " + ex.Message));
                return new PackageVerificationResult(false, checks, null, null);
            }

            var sigBytes = Read(entries, PackageManifest.SignatureFileName);
            var infoBytes = Read(entries, PackageManifest.SignatureInfoFileName);
            if (sigBytes is null || infoBytes is null)
            {
                checks.Add(new VerificationCheck("signature", false, "Package is not signed (manifest.sig / signature.json missing)."));
            }
            else
            {
                try
                {
                    signature = ManifestSerializer.DeserializeSignatureInfo(infoBytes);
                    var pem = trustedPublicKeyPemByKeyId(signature.KeyId);
                    if (pem is null)
                    {
                        checks.Add(new VerificationCheck("signature", false, $"Signing key '{signature.KeyId}' is not trusted."));
                    }
                    else if (signature.Algorithm != SignatureInfo.EcdsaP256Sha256)
                    {
                        checks.Add(new VerificationCheck("signature", false, $"Unsupported algorithm '{signature.Algorithm}'."));
                    }
                    else
                    {
                        var der = Convert.FromBase64String(System.Text.Encoding.ASCII.GetString(sigBytes).Trim());
                        var ok = EcdsaP256.Verify(pem, manifestBytes, der);
                        checks.Add(new VerificationCheck("signature", ok, ok ? $"valid, key {signature.KeyId}" : "Signature does not match manifest."));
                    }
                }
                catch (FormatException)
                {
                    checks.Add(new VerificationCheck("signature", false, "manifest.sig is not base64."));
                }
                catch (System.Text.Json.JsonException ex)
                {
                    checks.Add(new VerificationCheck("signature", false, "signature.json is not valid: " + ex.Message));
                }
            }

            foreach (var file in manifest.Files)
            {
                var content = Read(entries, file.Path);
                if (content is null)
                {
                    checks.Add(new VerificationCheck("file:" + file.Path, false, "Missing from package."));
                    continue;
                }

                if (content.LongLength != file.SizeBytes)
                {
                    checks.Add(new VerificationCheck("file:" + file.Path, false, $"Size {content.LongLength} differs from manifest {file.SizeBytes}."));
                    continue;
                }

                var hash = Sha256Hex.Compute(content);
                var match = Sha256Hex.Equals(hash, file.Sha256);
                checks.Add(new VerificationCheck("file:" + file.Path, match, match ? "sha256 ok" : "SHA-256 mismatch."));
            }

            var allowed = new HashSet<string>(manifest.Files.Select(f => f.Path), StringComparer.Ordinal)
            {
                PackageManifest.ManifestFileName, PackageManifest.SignatureFileName, PackageManifest.SignatureInfoFileName,
            };
            var extra = entries.Keys.Where(k => !allowed.Contains(k) && !k.EndsWith('/')).ToList();
            checks.Add(new VerificationCheck("extra-files", extra.Count == 0, extra.Count == 0 ? "none" : "Unexpected files: " + string.Join(", ", extra)));
        }

        return new PackageVerificationResult(checks.All(c => c.Passed), checks, manifest, signature);
    }

    /// <summary>Reads just the manifest (no verification) for display purposes.</summary>
    public static (byte[] ManifestBytes, PackageManifest Manifest) ReadManifest(Stream package)
    {
        ArgumentNullException.ThrowIfNull(package);
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(PackageManifest.ManifestFileName) ?? throw new InvalidDataException("manifest.json is missing.");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        return (bytes, ManifestSerializer.Deserialize(bytes));
    }

    private static byte[]? Read(IReadOnlyDictionary<string, ZipArchiveEntry> entries, string path)
    {
        if (!entries.TryGetValue(path, out var entry))
        {
            return null;
        }

        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
