# syntax=docker/dockerfile:1

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Directory.Build.props src/
COPY src/SimSwap.Contracts/*.csproj src/SimSwap.Contracts/packages.lock.json src/SimSwap.Contracts/
COPY src/SimSwap.ServiceDefaults/*.csproj src/SimSwap.ServiceDefaults/packages.lock.json src/SimSwap.ServiceDefaults/
COPY src/SimEventsProducer/*.csproj src/SimEventsProducer/packages.lock.json src/SimEventsProducer/
RUN dotnet restore src/SimEventsProducer/SimEventsProducer.csproj --locked-mode
COPY src/ src/
RUN RID=$([ "$TARGETARCH" = "arm64" ] && echo linux-arm64 || echo linux-x64) \
    && dotnet publish src/SimEventsProducer/SimEventsProducer.csproj --no-restore --runtime "$RID" --self-contained false \
       --configuration Release --output /app

# Chiseled: no shell, no package manager, runs as a non-root user. The "extra" variant
# adds ICU, which Microsoft.Data.SqlClient needs to open a connection.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS final
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "SimEventsProducer.dll"]
