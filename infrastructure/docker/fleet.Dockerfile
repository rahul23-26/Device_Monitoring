# Simulated gateways: real agent processes with synthetic sensors, plus the demo models and the demo runner.
# Build from the repository root:  docker build -f infrastructure/docker/fleet.Dockerfile -t edgeai/fleet .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EdgeAI.Shared src/EdgeAI.Shared
COPY src/EdgeAI.EdgeAgent src/EdgeAI.EdgeAgent
COPY tools tools
# The agent for real gateways is the native build of edge-agent.Dockerfile; here several share one .NET runtime.
RUN dotnet publish src/EdgeAI.EdgeAgent -c Release -o /out/agent -p:PublishAot=false \
 && dotnet publish tools/EdgeAI.DemoRunner -c Release -o /out/demo \
 && dotnet run --project tools/EdgeAI.ModelForge -c Release -- /out/models

FROM mcr.microsoft.com/dotnet/runtime:10.0
COPY --from=build /out /opt/edgeai
COPY infrastructure/docker/fleet-entrypoint.sh /opt/edgeai/
RUN mkdir -p /var/lib/edgeai-fleet && chown $APP_UID /var/lib/edgeai-fleet
USER $APP_UID
VOLUME ["/var/lib/edgeai-fleet"]
ENTRYPOINT ["bash", "/opt/edgeai/fleet-entrypoint.sh"]
