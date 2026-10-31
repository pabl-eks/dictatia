# syntax=docker/dockerfile:1.7

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Keep the default image portable: the public CA bundle is always available,
# while the optional corporate CA is supplied only by the corporate Compose
# override through a BuildKit secret.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates \
    && update-ca-certificates \
    && rm -rf /var/lib/apt/lists/*

RUN --mount=type=secret,id=corporate_ca,target=/run/secrets/corporate_ca,required=false \
    if [ -s /run/secrets/corporate_ca ]; then \
        cp /run/secrets/corporate_ca /usr/local/share/ca-certificates/dictatia-corporate-root.crt; \
        update-ca-certificates; \
    fi

COPY src/backend/Dictatia.Api/Dictatia.Api.csproj src/backend/Dictatia.Api/
RUN dotnet restore src/backend/Dictatia.Api/Dictatia.Api.csproj
COPY src/backend/Dictatia.Api/ src/backend/Dictatia.Api/
RUN dotnet publish src/backend/Dictatia.Api/Dictatia.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates ffmpeg \
    && update-ca-certificates \
    && rm -rf /var/lib/apt/lists/*

# The runtime also trusts the optional CA when the API calls external HTTPS
# services through the same corporate TLS-inspecting proxy.
RUN --mount=type=secret,id=corporate_ca,target=/run/secrets/corporate_ca,required=false \
    if [ -s /run/secrets/corporate_ca ]; then \
        cp /run/secrets/corporate_ca /usr/local/share/ca-certificates/dictatia-corporate-root.crt; \
        update-ca-certificates; \
    fi

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Dictatia.Api.dll"]
