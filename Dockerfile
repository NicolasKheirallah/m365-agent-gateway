# syntax=docker/dockerfile:1
# Multi-stage build: Fluent admin console -> self-contained server publish -> non-root runtime.
# Base images are pinned to multi-architecture manifest digests resolved from their registries.

FROM node:22-bookworm-slim@sha256:bb1bfa8eeb0ecbb463fc52f1b689d147b73f53cc57ab6cf0d22eb27504e27070 AS admin-console-build
ENV PNPM_HOME=/pnpm
ENV PATH=$PNPM_HOME:$PATH
RUN corepack enable && corepack prepare pnpm@12.30.1 --activate
WORKDIR /src/apps/admin-console
COPY apps/admin-console/package.json apps/admin-console/pnpm-lock.yaml apps/admin-console/pnpm-workspace.yaml ./
RUN pnpm install --frozen-lockfile
COPY apps/admin-console/ ./
# Vite writes to ../../src/M365Gateway.Server/wwwroot/admin relative to this workdir.
RUN pnpm build

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS server-build
WORKDIR /src
COPY .editorconfig Directory.Build.props Directory.Packages.props global.json ./
COPY src/M365Gateway.Core/M365Gateway.Core.csproj src/M365Gateway.Core/
COPY src/M365Gateway.Infrastructure/M365Gateway.Infrastructure.csproj src/M365Gateway.Infrastructure/
COPY src/M365Gateway.Server/M365Gateway.Server.csproj src/M365Gateway.Server/
RUN dotnet restore src/M365Gateway.Server/M365Gateway.Server.csproj
COPY src/ src/
COPY --from=admin-console-build /src/src/M365Gateway.Server/wwwroot/admin /src/src/M365Gateway.Server/wwwroot/admin
RUN dotnet publish src/M365Gateway.Server/M365Gateway.Server.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4 AS runtime
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    Gateway__DataDirectory=/data \
    Gateway__DeploymentMode=DockerSingleNode
RUN mkdir -p /data && chown "$APP_UID:$APP_UID" /data
COPY --from=server-build --chown=$APP_UID:$APP_UID /app/publish ./
USER $APP_UID
EXPOSE 8080
VOLUME ["/data"]
HEALTHCHECK --interval=30s --timeout=3s --start-period=20s --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/health/ready || exit 1
ENTRYPOINT ["dotnet", "M365Gateway.Server.dll"]
