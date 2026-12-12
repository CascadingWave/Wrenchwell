# syntax=docker/dockerfile:1
# Wrenchwell web image: Caddy (Apache-2.0, decision D76) serving the Angular production build and proxying /api to
# the API. TLS with licensee certificate files or Caddy's internal CA; no ACME, no OCSP fetch, admin API off
# (deploy/Caddyfile). Runs as a non-root user on 8080 (HTTP: /healthz and the redirect) and 8443 (HTTPS).
# Build from the repository root:  docker build -f docker/web.Dockerfile -t wrenchwell/web:<version> --build-arg WW_VERSION=<version> .
ARG NODE_IMAGE=node:24.15.0-bookworm-slim
ARG CADDY_IMAGE=caddy:2.10.2-alpine

FROM ${NODE_IMAGE} AS build
ENV NG_CLI_ANALYTICS=false PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1 npm_config_fund=false npm_config_audit=false
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npx ng build

FROM ${CADDY_IMAGE}
ARG WW_VERSION=0.0.0-local
LABEL org.opencontainers.image.title="Wrenchwell web (Caddy)" \
      org.opencontainers.image.vendor="CascadingWave" \
      org.opencontainers.image.version="${WW_VERSION}"
RUN addgroup -S -g 10001 wrenchwell && adduser -S -D -H -u 10001 -G wrenchwell wrenchwell \
 && mkdir -p /data/caddy /config/caddy && chown -R 10001:10001 /data /config
COPY --chown=root:root deploy/Caddyfile /etc/caddy/Caddyfile
COPY --from=build --chown=root:root /src/frontend/dist/wrenchwell-web/browser /srv
ENV XDG_DATA_HOME=/data XDG_CONFIG_HOME=/config WW_IMAGE_VERSION=${WW_VERSION}
USER 10001
EXPOSE 8080 8443
HEALTHCHECK --interval=15s --timeout=5s --start-period=10s --retries=5 \
  CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/healthz"]
ENTRYPOINT ["caddy", "run", "--config", "/etc/caddy/Caddyfile", "--adapter", "caddyfile"]
