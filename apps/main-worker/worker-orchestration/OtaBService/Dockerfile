FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/main-worker/integrations-core/IntegrationsCore.csproj integrations-core/
COPY apps/main-worker/worker-orchestration/OtaBService/OtaBService.csproj worker-orchestration/OtaBService/
RUN dotnet restore worker-orchestration/OtaBService/OtaBService.csproj
COPY apps/main-worker/integrations-core/ integrations-core/
COPY apps/main-worker/worker-orchestration/Shared/ worker-orchestration/Shared/
COPY apps/main-worker/worker-orchestration/OtaBService/ worker-orchestration/OtaBService/
RUN dotnet publish worker-orchestration/OtaBService/OtaBService.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Orchestration.OtaBService.dll"]
