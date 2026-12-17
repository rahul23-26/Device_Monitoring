using System.IO.Compression;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.Shared.Manifest;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Deployment;

/// <summary>
/// Install layout: models/&lt;versionId&gt;/ (immutable extracted package), with `current` and `previous`
/// pointers. Activation is a pointer swap, so rollback to the previous version is local and instant. Pointer
/// files are the source of truth (atomic rename); `current`/`previous` symlinks are maintained on Linux for
/// operators and are best-effort.
/// </summary>
public sealed class ModelStore
{
    private readonly string _root;
    private readonly ILogger<ModelStore> _logger;
    private readonly object _lock = new();

    public ModelStore(IOptions<AgentOptions> options, ILogger<ModelStore> logger) : this(options.Value.ModelsDirectory, logger) { }

    public ModelStore(string root, ILogger<ModelStore> logger)
    {
        _root = root;
        _logger = logger;
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public string VersionDirectory(Guid versionId) => Path.Combine(_root, versionId.ToString());

    public bool IsInstalled(Guid versionId) => File.Exists(Path.Combine(VersionDirectory(versionId), PackageManifest.ManifestFileName));

    public Guid? CurrentVersionId => ReadPointer("current");

    public Guid? PreviousVersionId => ReadPointer("previous");

    /// <summary>Extracts a verified package into a staging directory and moves it into place (never overwrites an installed version).</summary>
    public PackageManifest Install(Guid versionId, string packagePath)
    {
        var target = VersionDirectory(versionId);
        var staging = target + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            using (var zip = ZipFile.OpenRead(packagePath))
            {
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith('/'))
                    {
                        continue;
                    }

                    var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(Path.GetFullPath(staging) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("Package entry escapes the install directory: " + entry.FullName);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: false);
                }
            }

            var manifest = ManifestSerializer.Deserialize(File.ReadAllBytes(Path.Combine(staging, PackageManifest.ManifestFileName)));
            lock (_lock)
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                }

                Directory.Move(staging, target);
            }

            _logger.LogInformation("Installed model version {VersionId} ({Model} {Version}) to {Path}", versionId, manifest.ModelName, manifest.Version, target);
            return manifest;
        }
        catch
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            throw;
        }
    }

    public PackageManifest? ReadManifest(Guid versionId)
    {
        var path = Path.Combine(VersionDirectory(versionId), PackageManifest.ManifestFileName);
        return File.Exists(path) ? ManifestSerializer.Deserialize(File.ReadAllBytes(path)) : null;
    }

    /// <summary>Makes a version current; the former current becomes previous. Returns the manifest now active.</summary>
    public PackageManifest Activate(Guid versionId)
    {
        lock (_lock)
        {
            var manifest = ReadManifest(versionId) ?? throw new InvalidOperationException($"Version {versionId} is not installed.");
            var current = CurrentVersionId;
            if (current is { } c && c != versionId)
            {
                WritePointer("previous", c);
            }

            WritePointer("current", versionId);
            _logger.LogInformation("Activated model version {VersionId}; previous is {Previous}", versionId, PreviousVersionId);
            return manifest;
        }
    }

    /// <summary>Removes the current pointer: the device runs no model until the next activation.</summary>
    public void Deactivate()
    {
        lock (_lock)
        {
            foreach (var name in new[] { "current.link", "current" })
            {
                var path = Path.Combine(_root, name);
                if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
                {
                    File.Delete(path);
                }
            }

            _logger.LogInformation("Model deactivated; no version is current");
        }
    }

    /// <summary>Removes installed versions that are neither current nor previous (keeps the rollback target on disk).</summary>
    public int Prune()
    {
        lock (_lock)
        {
            var keep = new HashSet<Guid> { CurrentVersionId ?? Guid.Empty, PreviousVersionId ?? Guid.Empty };
            var removed = 0;
            foreach (var dir in Directory.EnumerateDirectories(_root))
            {
                if (Guid.TryParse(Path.GetFileName(dir), out var id) && !keep.Contains(id))
                {
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
            }

            return removed;
        }
    }

    private Guid? ReadPointer(string name)
    {
        var path = Path.Combine(_root, name + ".link");
        if (!File.Exists(path))
        {
            return null;
        }

        return Guid.TryParse(File.ReadAllText(path).Trim(), out var id) && IsInstalled(id) ? id : null;
    }

    private void WritePointer(string name, Guid versionId)
    {
        var path = Path.Combine(_root, name + ".link");
        var temp = path + ".tmp";
        File.WriteAllText(temp, versionId.ToString());
        File.Move(temp, path, overwrite: true);

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var link = Path.Combine(_root, name);
                if (File.Exists(link) || Directory.Exists(link))
                {
                    File.Delete(link);
                }

                File.CreateSymbolicLink(link, versionId.ToString());
            }
            catch (IOException ex)
            {
                _logger.LogDebug("Symlink {Name} not updated: {Error}", name, ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogDebug("Symlink {Name} not updated: {Error}", name, ex.Message);
            }
        }
    }
}
