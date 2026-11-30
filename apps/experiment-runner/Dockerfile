FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/experiment-runner/ apps/experiment-runner/
COPY apps/main-worker/integrations-core/ apps/main-worker/integrations-core/
RUN dotnet publish apps/experiment-runner/ExperimentRunner.csproj -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ .
USER $APP_UID
ENTRYPOINT ["dotnet", "ExperimentRunner.dll", "proxy", "/app/faults.json"]
