# TaskRite API and its database migrator in one image. compose.yaml builds and starts it with everything else it needs.
# The SDK version is the one in global.json.
FROM mcr.microsoft.com/dotnet/sdk:10.0.403 AS build
WORKDIR /source

# Packages are restored in their own layer, so a code change does not download them again.
COPY global.json TaskRite.Api.csproj ./
COPY src/TaskRite.Api.Application/*.csproj src/TaskRite.Api.Application/
COPY src/TaskRite.Api.Infrastructure/*.csproj src/TaskRite.Api.Infrastructure/
COPY src/TaskRite.DatabaseMigrator/*.csproj src/TaskRite.DatabaseMigrator/
RUN dotnet restore TaskRite.Api.csproj

COPY Program.cs appsettings.json ./
COPY Controllers Controllers
COPY Extensions Extensions
COPY HealthChecks HealthChecks
COPY Hubs Hubs
COPY Middleware Middleware
COPY database/migrations database/migrations
COPY database/postgresql/migrations database/postgresql/migrations
COPY src src
COPY wwwroot wwwroot
RUN dotnet publish TaskRite.Api.csproj --no-restore -c Release -p:UseAppHost=false -o /publish/api \
 && dotnet publish src/TaskRite.DatabaseMigrator/TaskRite.DatabaseMigrator.csproj --no-restore -c Release -p:UseAppHost=false -o /publish/migrator

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/api .
COPY --from=build /publish/migrator /migrator
# Uploaded files and the key ring. A volume mounted here takes over this owner.
RUN mkdir -p /data && chown "$APP_UID" /data
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "TaskRite.Api.dll"]
