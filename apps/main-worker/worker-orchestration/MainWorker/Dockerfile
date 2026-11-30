FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/main-worker/integrations-core/IntegrationsCore.csproj integrations-core/
COPY apps/main-worker/worker-orchestration/MainWorker/MainWorker.csproj worker-orchestration/MainWorker/
RUN dotnet restore worker-orchestration/MainWorker/MainWorker.csproj
COPY apps/main-worker/integrations-core/ integrations-core/
COPY apps/main-worker/worker-orchestration/Shared/ worker-orchestration/Shared/
COPY apps/main-worker/worker-orchestration/MainWorker/ worker-orchestration/MainWorker/
RUN dotnet publish worker-orchestration/MainWorker/MainWorker.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /app/state && chown "$APP_UID" /app/state
USER $APP_UID
ENTRYPOINT ["dotnet", "Orchestration.MainWorker.dll"]
