# Simulated gateways: the native agent that real gateways run, with synthetic sensors, plus the demo models and the demo runner.
# Build from the repository root:  docker build -f infrastructure/docker/fleet.Dockerfile -t edgeai/fleet .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EdgeAI.Shared src/EdgeAI.Shared
COPY src/EdgeAI.EdgeAgent src/EdgeAI.EdgeAgent
COPY tools tools
RUN dotnet publish src/EdgeAI.EdgeAgent -c Release --use-current-runtime -o /out/agent \
 && dotnet publish tools/EdgeAI.DemoRunner -c Release -o /out/demo \
 && dotnet run --project tools/EdgeAI.ModelForge -c Release -- /out/models

FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN apt-get update && apt-get install -y --no-install-recommends libssl3t64 libstdc++6 && rm -rf /var/lib/apt/lists/*
COPY --from=build /out /opt/edgeai
COPY infrastructure/docker/fleet-entrypoint.sh /opt/edgeai/
RUN mkdir -p /var/lib/edgeai-fleet && chown $APP_UID /var/lib/edgeai-fleet
USER $APP_UID
VOLUME ["/var/lib/edgeai-fleet"]
# No port to probe: healthy while the runner that keeps the gateways alive runs. Their own state is on the Devices page.
HEALTHCHECK --interval=30s --timeout=5s --retries=3 CMD ["sh", "-c", "kill -0 1"]
ENTRYPOINT ["bash", "/opt/edgeai/fleet-entrypoint.sh"]
