FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/main-worker/integrations-core/IntegrationsCore.csproj integrations-core/
COPY apps/main-worker/batch/Batch.csproj batch/
RUN dotnet restore batch/Batch.csproj
COPY apps/main-worker/integrations-core/ integrations-core/
COPY apps/main-worker/batch/ batch/
RUN dotnet publish batch/Batch.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /app/state && chown "$APP_UID" /app/state
USER $APP_UID
ENTRYPOINT ["dotnet", "Batch.dll"]
