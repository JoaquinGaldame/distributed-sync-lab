FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/main-worker/integrations-core/IntegrationsCore.csproj integrations-core/
COPY apps/main-worker/event-driven/OtaBService/OtaBService.csproj event-driven/OtaBService/
RUN dotnet restore event-driven/OtaBService/OtaBService.csproj
COPY apps/main-worker/integrations-core/ integrations-core/
COPY apps/main-worker/event-driven/Shared/ event-driven/Shared/
COPY apps/main-worker/event-driven/OtaBService/ event-driven/OtaBService/
RUN dotnet publish event-driven/OtaBService/OtaBService.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /app/state && chown "$APP_UID" /app/state
USER $APP_UID
ENTRYPOINT ["dotnet", "Events.OtaBService.dll"]
