# The Funnel API image. Built from the repository root, which holds the shared build settings:
#   docker build -f src/funnel/JobFunnel.Funnel.Api/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is reused while only source code changes.
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/shared/JobFunnel.Hosting/JobFunnel.Hosting.csproj src/shared/JobFunnel.Hosting/
COPY src/shared/JobFunnel.Messaging/JobFunnel.Messaging.csproj src/shared/JobFunnel.Messaging/
COPY src/shared/JobFunnel.Telemetry/JobFunnel.Telemetry.csproj src/shared/JobFunnel.Telemetry/
COPY src/funnel/JobFunnel.Funnel.Domain/JobFunnel.Funnel.Domain.csproj src/funnel/JobFunnel.Funnel.Domain/
COPY src/funnel/JobFunnel.Funnel.Application/JobFunnel.Funnel.Application.csproj src/funnel/JobFunnel.Funnel.Application/
COPY src/funnel/JobFunnel.Funnel.Infrastructure/JobFunnel.Funnel.Infrastructure.csproj src/funnel/JobFunnel.Funnel.Infrastructure/
COPY src/funnel/JobFunnel.Funnel.Api/JobFunnel.Funnel.Api.csproj src/funnel/JobFunnel.Funnel.Api/
RUN dotnet restore src/funnel/JobFunnel.Funnel.Api/JobFunnel.Funnel.Api.csproj

# The analyzer settings, which mark the EF Core migrations as generated code, as in CI.
COPY .editorconfig ./
COPY src/shared/ src/shared/
COPY src/funnel/ src/funnel/
RUN dotnet publish src/funnel/JobFunnel.Funnel.Api/JobFunnel.Funnel.Api.csproj \
    --no-restore --configuration Release --output /app -p:UseAppHost=false

# Chiseled: no shell and no package manager, so little for a scanner to flag or an intruder to use.
# The extra variant adds ICU and time zone data, which SQL Server's client and dates need.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app .

# The base image's non-root user, by number, so Kubernetes can verify runAsNonRoot.
USER 1654
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobFunnel.Funnel.Api.dll"]
