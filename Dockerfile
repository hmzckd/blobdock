FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY src/BlobDock.Core/BlobDock.Core.csproj src/BlobDock.Core/
COPY src/BlobDock.Api/BlobDock.Api.csproj src/BlobDock.Api/
COPY src/BlobDock.Worker/BlobDock.Worker.csproj src/BlobDock.Worker/
RUN dotnet restore src/BlobDock.Api/BlobDock.Api.csproj -a $TARGETARCH \
    && dotnet restore src/BlobDock.Worker/BlobDock.Worker.csproj -a $TARGETARCH
COPY src/BlobDock.Core/ src/BlobDock.Core/
COPY src/BlobDock.Api/ src/BlobDock.Api/
COPY src/BlobDock.Worker/ src/BlobDock.Worker/
RUN dotnet publish src/BlobDock.Api/BlobDock.Api.csproj -c Release -a $TARGETARCH -o /out/api --no-restore \
    && dotnet publish src/BlobDock.Worker/BlobDock.Worker.csproj -c Release -a $TARGETARCH -o /out/worker --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api .
USER $APP_UID
ENTRYPOINT ["dotnet", "BlobDock.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS worker
WORKDIR /app
COPY --from=build /out/worker .
USER $APP_UID
ENTRYPOINT ["dotnet", "BlobDock.Worker.dll"]
