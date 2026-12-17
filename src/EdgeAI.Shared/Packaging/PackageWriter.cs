using System.IO.Compression;
using EdgeAI.Shared.Manifest;

namespace EdgeAI.Shared.Packaging;

/// <summary>Writes an .edgepkg (zip). Entries are written in a fixed order with fixed timestamps so repackaging the same content yields the same bytes.</summary>
public static class PackageWriter
{
    private static readonly DateTimeOffset FixedTimestamp = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Writes manifest.json (exact bytes) plus every content file. Signature files are added separately by <see cref="AddSignature"/>.</summary>
    public static void Write(Stream destination, byte[] manifestBytes, IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(manifestBytes);
        ArgumentNullException.ThrowIfNull(files);

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        AddEntry(zip, PackageManifest.ManifestFileName, manifestBytes);
        foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            AddEntry(zip, path, content);
        }
    }

    /// <summary>Rewrites the package with manifest.sig and signature.json appended (zip entries cannot be added in place to a stream reliably).</summary>
    public static void AddSignature(Stream source, Stream destination, byte[] derSignature, SignatureInfo info)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(derSignature);
        ArgumentNullException.ThrowIfNull(info);

        using var input = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        using var output = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in input.Entries.Where(e => e.FullName is not (PackageManifest.SignatureFileName or PackageManifest.SignatureInfoFileName)))
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            AddEntry(output, entry.FullName, buffer.ToArray());
        }

        // cosign-compatible: manifest.sig holds the base64 DER signature as text.
        AddEntry(output, PackageManifest.SignatureFileName, System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(derSignature)));
        AddEntry(output, PackageManifest.SignatureInfoFileName, ManifestSerializer.SerializeSignatureInfo(info));
    }

    private static void AddEntry(ZipArchive zip, string path, byte[] content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedTimestamp;
        using var stream = entry.Open();
        stream.Write(content);
    }
}
