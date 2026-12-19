# Native AOT build of the edge agent (B-08). Build from the repository root:
#   docker build -f infrastructure/docker/edge-agent.Dockerfile --build-arg RID=linux-x64   -t edgeai/agent:x64   .
#   docker build -f infrastructure/docker/edge-agent.Dockerfile --build-arg RID=linux-arm64 -t edgeai/agent:arm64 . --platform linux/arm64
ARG RID=linux-x64
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG RID
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EdgeAI.Shared/EdgeAI.Shared.csproj src/EdgeAI.Shared/
COPY src/EdgeAI.EdgeAgent/EdgeAI.EdgeAgent.csproj src/EdgeAI.EdgeAgent/
RUN dotnet restore src/EdgeAI.EdgeAgent/EdgeAI.EdgeAgent.csproj -r $RID
COPY src/EdgeAI.Shared src/EdgeAI.Shared
COPY src/EdgeAI.EdgeAgent src/EdgeAI.EdgeAgent
RUN dotnet publish src/EdgeAI.EdgeAgent/EdgeAI.EdgeAgent.csproj -c Release -r $RID -o /out --no-restore

# Runtime: no .NET needed, only libc/ssl/icu-less (InvariantGlobalization) and the ONNX Runtime native library.
FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates libssl3 libstdc++6 && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 10010 --home /var/lib/edgeai edgeai && mkdir -p /var/lib/edgeai /etc/edgeai && chown -R edgeai /var/lib/edgeai /etc/edgeai
COPY --from=build /out/edgeai-agent /out/agent.json /out/*.so /opt/edgeai/
USER edgeai
WORKDIR /opt/edgeai
VOLUME ["/var/lib/edgeai"]
# The agent opens no port. Healthy while its process runs; the platform sees its real state from the heartbeats.
HEALTHCHECK --interval=30s --timeout=5s --retries=3 CMD ["sh", "-c", "kill -0 1"]
ENTRYPOINT ["/opt/edgeai/edgeai-agent"]
