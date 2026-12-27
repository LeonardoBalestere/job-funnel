# The Catalog Worker image. Built from the repository root, which holds the shared build settings:
#   docker build -f src/catalog/JobFunnel.Catalog.Worker/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is reused while only source code changes.
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/shared/JobFunnel.Hosting/JobFunnel.Hosting.csproj src/shared/JobFunnel.Hosting/
COPY src/shared/JobFunnel.Messaging/JobFunnel.Messaging.csproj src/shared/JobFunnel.Messaging/
COPY src/shared/JobFunnel.Telemetry/JobFunnel.Telemetry.csproj src/shared/JobFunnel.Telemetry/
COPY src/catalog/JobFunnel.Catalog.Domain/JobFunnel.Catalog.Domain.csproj src/catalog/JobFunnel.Catalog.Domain/
COPY src/catalog/JobFunnel.Catalog.Application/JobFunnel.Catalog.Application.csproj src/catalog/JobFunnel.Catalog.Application/
COPY src/catalog/JobFunnel.Catalog.Infrastructure/JobFunnel.Catalog.Infrastructure.csproj src/catalog/JobFunnel.Catalog.Infrastructure/
COPY src/catalog/JobFunnel.Catalog.Worker/JobFunnel.Catalog.Worker.csproj src/catalog/JobFunnel.Catalog.Worker/
RUN dotnet restore src/catalog/JobFunnel.Catalog.Worker/JobFunnel.Catalog.Worker.csproj

# The analyzer settings, as in CI.
COPY .editorconfig ./
COPY src/shared/ src/shared/
COPY src/catalog/ src/catalog/
RUN dotnet publish src/catalog/JobFunnel.Catalog.Worker/JobFunnel.Catalog.Worker.csproj \
    --no-restore --configuration Release --output /app -p:UseAppHost=false

# Chiseled: no shell and no package manager, so little for a scanner to flag or an intruder to use.
# The extra variant adds ICU and time zone data, as in the Funnel image, so culture-aware text and
# dates behave as in the tests.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app .

# The base image's non-root user, by number, so Kubernetes can verify runAsNonRoot.
USER 1654
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobFunnel.Catalog.Worker.dll"]
