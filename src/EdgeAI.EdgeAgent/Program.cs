using EdgeAI.EdgeAgent;
using Microsoft.Extensions.Logging;

// Configuration: agent.json next to the binary or at /etc/edgeai/agent.json, then EDGEAGENT_* environment variables.
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddJsonFile("agent.json", optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile("/etc/edgeai/agent.json", optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables("EDGEAGENT_");
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    o.UseUtcTimestamp = true;
});

builder.Services.AddEdgeAgent(builder.Configuration);

await builder.Build().RunAsync();
