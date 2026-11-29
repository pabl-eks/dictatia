# syntax=docker/dockerfile:1.7

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

# Keep the default image portable: the public CA bundle is always available,
# while the optional corporate CA is supplied only by the corporate Compose
# override through a BuildKit secret.
# Use the Ubuntu Azure archive for the AMD64 sources. ARM64 uses Ubuntu Ports.
RUN sed -Ei 's@http://(archive|security)\.ubuntu\.com/ubuntu/@http://azure.archive.ubuntu.com/ubuntu/@g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates \
    && update-ca-certificates \
    && rm -rf /var/lib/apt/lists/*

RUN --mount=type=secret,id=corporate_ca,target=/run/secrets/corporate_ca,required=false \
    if [ -s /run/secrets/corporate_ca ]; then \
        cp /run/secrets/corporate_ca /usr/local/share/ca-certificates/dictatia-corporate-root.crt; \
        update-ca-certificates; \
    fi

COPY src/backend/Dictatia.Api/Dictatia.Api.csproj src/backend/Dictatia.Api/
RUN dotnet restore src/backend/Dictatia.Api/Dictatia.Api.csproj -a "$TARGETARCH"
COPY src/backend/Dictatia.Api/ src/backend/Dictatia.Api/
RUN dotnet publish src/backend/Dictatia.Api/Dictatia.Api.csproj -c Release -a "$TARGETARCH" -o /app/publish --no-restore

FROM build AS production-artifacts
RUN rm /app/publish/appsettings.Development.json

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime-base
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
RUN sed -Ei 's@http://(archive|security)\.ubuntu\.com/ubuntu/@http://azure.archive.ubuntu.com/ubuntu/@g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates ffmpeg \
    && update-ca-certificates \
    && rm -rf /var/lib/apt/lists/*

FROM runtime-base AS production
# Keep the official package independent of a source repository link.
LABEL org.opencontainers.image.source=""
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -m 0700 -o app -g app /var/lib/dictatia/keys /var/lib/dictatia/private-note-audio
COPY --from=production-artifacts /app/publish .
COPY --chmod=0555 deploy/production/bootstrap-owner.sh /usr/local/bin/dictatia-bootstrap-owner
USER app
ENTRYPOINT ["sh", "-c", "umask 077; exec dotnet Dictatia.Api.dll \"$@\"", "dictatia-api"]

FROM runtime-base AS runtime

# The runtime also trusts the optional CA when the API calls external HTTPS
# services through the same corporate TLS-inspecting proxy.
RUN --mount=type=secret,id=corporate_ca,target=/run/secrets/corporate_ca,required=false \
    if [ -s /run/secrets/corporate_ca ]; then \
        cp /run/secrets/corporate_ca /usr/local/share/ca-certificates/dictatia-corporate-root.crt; \
        update-ca-certificates; \
    fi

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Dictatia.Api.dll"]
