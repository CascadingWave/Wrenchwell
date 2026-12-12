# syntax=docker/dockerfile:1
# Wrenchwell Worker image (background jobs per organization; only /healthz is served, on 5401).
# Build from the repository root:  docker build -f docker/worker.Dockerfile -t wrenchwell/worker:<version> --build-arg WW_VERSION=<version> .
ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.403-noble
ARG DOTNET_RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble

FROM ${DOTNET_SDK_IMAGE} AS build
ENV DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
# no symbols (the .pdb files would carry source-link addresses of the source repository), no native app host
ENV PUBLISH_FLAGS="-p:DebugType=none -p:DebugSymbols=false -p:EnableSourceLink=false -p:UseAppHost=false -p:GenerateDocumentationFile=false"
WORKDIR /src
COPY backend/global.json backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/src/ backend/src/
COPY docs/licence-register.md docs/licence-register.md
RUN dotnet publish backend/src/Wrenchwell.Worker/Wrenchwell.Worker.csproj -c Release -o /out/worker --nologo $PUBLISH_FLAGS

FROM ${DOTNET_RUNTIME_IMAGE}
ARG WW_VERSION=0.0.0-local
LABEL org.opencontainers.image.title="Wrenchwell Worker" \
      org.opencontainers.image.vendor="CascadingWave" \
      org.opencontainers.image.version="${WW_VERSION}"
ENV ASPNETCORE_URLS=http://+:5401 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_EnableDiagnostics=0 \
    Logging__Console__FormatterName=json \
    WW_IMAGE_VERSION=${WW_VERSION}
RUN mkdir -p /data/files /data/keys /data/packs && chown -R "$APP_UID:$APP_UID" /data
COPY --from=build --chown=root:root /out/worker /app/worker
WORKDIR /app/worker
USER $APP_UID
EXPOSE 5401
HEALTHCHECK --interval=15s --timeout=5s --start-period=30s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/5401 && printf 'GET /healthz HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3 && head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "/app/worker/Wrenchwell.Worker.dll"]
