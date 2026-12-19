using System.Globalization;
using EdgeAI.EdgeAgent;
using EdgeAI.EdgeAgent.Background;
using EdgeAI.EdgeAgent.Logging;
using EdgeAI.EdgeAgent.Problems;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Configuration: agent.json next to the binary or at /etc/edgeai/agent.json, then EDGEAGENT_* environment variables.
var dataDirectory = AgentProcess.DataDirectory(AgentProcess.ReadSettings(args));

// --background, --supervise, --stop, --status: run the agent without a window, look after it, stop it, ask about it.
if (AgentProcess.IsCommand(args))
{
    return await AgentProcess.RunCommandAsync(args, dataDirectory, Console.Out);
}

// One agent per data folder: two would share one identity, one buffer and one model store.
using var instance = InstanceLock.TryTake(AgentProcess.AgentLock(dataDirectory));
if (instance is null)
{
    var pid = InstanceLock.Pid(AgentProcess.AgentLock(dataDirectory));
    Console.Error.WriteLine($"An EdgeAI agent already runs for {dataDirectory} (process {pid?.ToString(CultureInfo.InvariantCulture) ?? "?"}). This one stops.");
    return AgentProcess.ExitAlreadyRunning;
}

var builder = Host.CreateApplicationBuilder(AgentProcess.HostArguments(args));
builder.Configuration.AddJsonFile("agent.json", optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile("/etc/edgeai/agent.json", optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables("EDGEAGENT_");

// Problems the agent logs as errors are also reported to the platform; every line goes to data/logs as well, since an agent in the
// background has no window to show them in.
var journal = new ProblemJournal();
builder.Services.AddSingleton(journal);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    o.UseUtcTimestamp = true;
});
builder.Logging.AddProvider(new AgentLogFile(AgentLogFile.LogDirectory(dataDirectory)));
builder.Logging.AddProvider(new ProblemLoggerProvider(journal));

builder.Services.AddEdgeAgent(builder.Configuration);

// Installed as a Windows service by start-agent.cmd (run as administrator): runs from the start of Windows, before anybody signs in, and
// Windows starts it again after a crash. Started any other way (window, --background, systemd on Linux) this changes nothing.
builder.Services.AddWindowsService(o => o.ServiceName = "EdgeAI agent");

await builder.Build().RunAsync();
return Environment.ExitCode;
