FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/main-worker/integrations-core/IntegrationsCore.csproj integrations-core/
COPY apps/main-worker/event-driven/OtaAService/OtaAService.csproj event-driven/OtaAService/
RUN dotnet restore event-driven/OtaAService/OtaAService.csproj
COPY apps/main-worker/integrations-core/ integrations-core/
COPY apps/main-worker/event-driven/Shared/ event-driven/Shared/
COPY apps/main-worker/event-driven/OtaAService/ event-driven/OtaAService/
RUN dotnet publish event-driven/OtaAService/OtaAService.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /app/state && chown "$APP_UID" /app/state
USER $APP_UID
ENTRYPOINT ["dotnet", "Events.OtaAService.dll"]
