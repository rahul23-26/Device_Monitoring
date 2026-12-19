using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace EdgeAI.API;

/// <summary>
/// Serves the agent packages under /downloads when Downloads:Root names their folder (scripts/package-agent.ps1 fills it).
/// The "Add Device" page reads downloads/agents.json from there and links the package of the device's system.
/// Anonymous on purpose: a new device has no sign-in yet. The folder holds only the agent and the platform's public
/// certificate; the one-time registration key is in the start file, which the page creates for each device.
/// </summary>
public static class AgentDownloads
{
    public const string Path = "/downloads";

    public static void UseAgentDownloads(this WebApplication app)
    {
        if (app.Configuration["Downloads:Root"] is not { Length: > 0 } root)
        {
            return;
        }

        var folder = System.IO.Path.GetFullPath(root);
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AgentDownloads));
        if (!Directory.Exists(folder))
        {
            logger.LogWarning("Downloads:Root {Folder} does not exist; agent packages are not offered. Run scripts/package-agent.ps1 to create it", folder);
            return;
        }

        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = Path,
            FileProvider = new PhysicalFileProvider(folder),
            // Only known types (zip, json, pem ...): nothing else in the folder is handed out by accident.
            ServeUnknownFileTypes = false,
            OnPrepareResponse = file =>
            {
                var headers = file.Context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                // A new package keeps its name, so every download asks whether it changed.
                headers.CacheControl = "no-cache";
            },
        });
        logger.LogInformation("Agent packages are offered under {Path} from {Folder}", Path, folder);
    }
}
