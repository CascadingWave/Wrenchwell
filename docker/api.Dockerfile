# syntax=docker/dockerfile:1
# Wrenchwell API image (PLT-01). Also carries Wrenchwell.Tools (bootstrap, migrate, bootstrap-admin, audit-verify,
# tenant-export/-import, ops-record) under /app/tools, run through the compose "tools" service.
# Build from the repository root:  docker build -f docker/api.Dockerfile -t wrenchwell/api:<version> --build-arg WW_VERSION=<version> .
# Base images are pinned by tag; the tags are recorded in docs/licence-register.md and docs/library-currency.md.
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
RUN dotnet publish backend/src/Wrenchwell.Api/Wrenchwell.Api.csproj -c Release -o /out/api --nologo $PUBLISH_FLAGS \
 && dotnet publish backend/src/Wrenchwell.Tools/Wrenchwell.Tools.csproj -c Release -o /out/tools --nologo $PUBLISH_FLAGS

FROM ${DOTNET_RUNTIME_IMAGE}
ARG WW_VERSION=0.0.0-local
LABEL org.opencontainers.image.title="Wrenchwell API" \
      org.opencontainers.image.vendor="CascadingWave" \
      org.opencontainers.image.version="${WW_VERSION}"
# No telemetry, no diagnostics IPC files (read-only root filesystem), JSON logs on stdout (PLT-01 AC1).
ENV ASPNETCORE_URLS=http://+:5400 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_EnableDiagnostics=0 \
    Logging__Console__FormatterName=json \
    WW_IMAGE_VERSION=${WW_VERSION}
# The data folders exist in the image, owned by the non-root user, so new named volumes inherit that owner.
RUN mkdir -p /data/files /data/keys /data/packs /backups && chown -R "$APP_UID:$APP_UID" /data /backups
COPY --from=build --chown=root:root /out/api /app/api
COPY --from=build --chown=root:root /out/tools /app/tools
WORKDIR /app/api
USER $APP_UID
EXPOSE 5400
HEALTHCHECK --interval=15s --timeout=5s --start-period=30s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/5400 && printf 'GET /healthz HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3 && head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "/app/api/Wrenchwell.Api.dll"]
