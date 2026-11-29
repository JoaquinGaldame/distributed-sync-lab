FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP_DIR
ARG APP_NAME
WORKDIR /src
COPY apps/${APP_DIR}/${APP_NAME}.csproj ./
RUN dotnet restore "${APP_NAME}.csproj"
COPY apps/${APP_DIR}/ ./
RUN dotnet publish "${APP_NAME}.csproj" --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG APP_NAME
ENV APP_DLL=${APP_NAME}.dll
WORKDIR /app
COPY --from=build /publish/ ./
USER $APP_UID
EXPOSE 8080
CMD ["sh", "-c", "exec dotnet \"$APP_DLL\""]
