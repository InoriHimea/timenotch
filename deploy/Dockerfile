# SPDX-License-Identifier: AGPL-3.0-or-later
# TimeNotch — Multi-Stage Single-Container Build (.NET 10 + Next.js Static Export + FFmpeg/fpcalc/CIFS/NFS)

# Stage 1: Build Next.js static console (arch-independent static export)
FROM --platform=$BUILDPLATFORM node:22-alpine AS web-build
WORKDIR /src/web
ENV COREPACK_ENABLE_DOWNLOAD_PROMPT=0 \
    NEXT_TELEMETRY_DISABLED=1
RUN corepack enable && corepack prepare pnpm@11.1.0 --activate
COPY web/package.json web/pnpm-lock.yaml ./
RUN pnpm install --frozen-lockfile
COPY web/ ./
RUN pnpm exec next build

# Stage 2: Build & publish .NET 10 server + built-in plugins (framework-dependent with multi-arch native assets)
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet-build
WORKDIR /src
COPY Directory.Build.props TimeNotch.sln ./
COPY src/ ./src/
RUN dotnet restore src/TimeNotch.Server/TimeNotch.Server.csproj
RUN dotnet publish src/TimeNotch.Server/TimeNotch.Server.csproj \
    -c Release \
    -o /app/publish \
    --no-restore
COPY --from=web-build /src/web/out /app/publish/wwwroot

# Stage 3: Runtime image with FFmpeg, Chromaprint (fpcalc), CIFS & NFS utilities
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

LABEL org.opencontainers.image.title="TimeNotch" \
      org.opencontainers.image.description="Standalone Media Timeline Sync Hub for Jellyfin, Silo, Tofa, and Kodi/Infuse .edl" \
      org.opencontainers.image.url="https://github.com/InoriHimea/timenotch" \
      org.opencontainers.image.source="https://github.com/InoriHimea/timenotch" \
      org.opencontainers.image.licenses="AGPL-3.0-or-later"

RUN apt-get update && apt-get install -y --no-install-recommends \
        ffmpeg \
        libchromaprint-tools \
        cifs-utils \
        nfs-common \
        curl \
        ca-certificates \
    && if [ "$(dpkg --print-architecture)" = "amd64" ]; then \
        apt-get install -y --no-install-recommends intel-media-va-driver mesa-va-drivers; \
    fi \
    && rm -rf /var/lib/apt/lists/*

COPY --from=dotnet-build /app/publish ./

ENV ASPNETCORE_URLS=http://0.0.0.0:5180 \
    TIMENOTCH_DATA_DIR=/config \
    DOTNET_EnableDiagnostics=0

VOLUME ["/config", "/media"]
EXPOSE 5180

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD curl -fsS http://127.0.0.1:5180/healthz >/dev/null || exit 1

ENTRYPOINT ["dotnet", "TimeNotch.Server.dll"]
