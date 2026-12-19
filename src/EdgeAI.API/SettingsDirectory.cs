using Microsoft.Extensions.Configuration.KeyPerFile;
using Microsoft.Extensions.FileProviders;

namespace EdgeAI.API;

/// <summary>
/// Settings an administrator gives the platform after the installation, as files in a folder of the platform's own data:
/// a file named <c>Assistant__ApiKey</c> holds the setting <c>Assistant:ApiKey</c>. Meant for an installation whose secrets
/// cannot be supplied from outside (a deployment portal builds from the repository, and no key belongs there).
/// The folder is writable by the platform, so only the settings named here are read from it: a file placed there by
/// mistake or by an attacker must not replace the signing key, the database address or any other setting.
/// </summary>
public static class SettingsDirectory
{
    public const string ConfigurationKey = "SettingsDirectory";

    /// <summary>Sections that may be set from the folder.</summary>
    public static readonly IReadOnlyList<string> AllowedSections = ["Assistant"];

    /// <summary>Adds the folder as a configuration source; it wins over the sources added before. A missing folder is not an error.</summary>
    public static IConfigurationBuilder AddSettingsDirectory(this IConfigurationBuilder builder, string? directory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return builder;
        }

        return builder.AddKeyPerFile(source =>
        {
            source.FileProvider = new PhysicalFileProvider(directory);
            source.Optional = true;
            source.IgnoreCondition = name => !IsAllowed(name);
        });
    }

    /// <summary>True for a file name such as <c>Assistant__ApiKey</c>: a setting inside an allowed section.</summary>
    public static bool IsAllowed(string fileName) =>
        fileName is not null && AllowedSections.Any(section => fileName.StartsWith(section + "__", StringComparison.OrdinalIgnoreCase) && fileName.Length > section.Length + 2);
}
