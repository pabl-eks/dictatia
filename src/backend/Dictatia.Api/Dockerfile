FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/backend/Dictatia.Api/Dictatia.Api.csproj src/backend/Dictatia.Api/
RUN dotnet restore src/backend/Dictatia.Api/Dictatia.Api.csproj
COPY src/backend/Dictatia.Api/ src/backend/Dictatia.Api/
RUN dotnet publish src/backend/Dictatia.Api/Dictatia.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Dictatia.Api.dll"]
