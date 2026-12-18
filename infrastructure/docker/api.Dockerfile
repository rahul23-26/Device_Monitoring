# Platform API. Build from the repository root:  docker build -f infrastructure/docker/api.Dockerfile -t edgeai/api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EdgeAI.Domain/EdgeAI.Domain.csproj src/EdgeAI.Domain/
COPY src/EdgeAI.Shared/EdgeAI.Shared.csproj src/EdgeAI.Shared/
COPY src/EdgeAI.Integration/EdgeAI.Integration.csproj src/EdgeAI.Integration/
COPY src/EdgeAI.Application/EdgeAI.Application.csproj src/EdgeAI.Application/
COPY src/EdgeAI.Infrastructure/EdgeAI.Infrastructure.csproj src/EdgeAI.Infrastructure/
COPY src/EdgeAI.API/EdgeAI.API.csproj src/EdgeAI.API/
RUN dotnet restore src/EdgeAI.API/EdgeAI.API.csproj
COPY database/07_seed_data database/07_seed_data
COPY src src
RUN dotnet publish src/EdgeAI.API/EdgeAI.API.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
# Named volumes take over this owner, so the process can write without being root.
RUN mkdir -p /var/lib/edgeai/storage /var/lib/edgeai/keys && chown -R $APP_UID /var/lib/edgeai
USER $APP_UID
HEALTHCHECK --interval=10s --timeout=5s --start-period=60s --retries=6 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/ready HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "EdgeAI.API.dll"]
