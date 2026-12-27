# The Dashboard Api image. Built from the repository root, which holds the shared build settings:
#   docker build -f src/dashboard/JobFunnel.Dashboard.Api/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is reused while only source code changes.
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/shared/JobFunnel.Hosting/JobFunnel.Hosting.csproj src/shared/JobFunnel.Hosting/
COPY src/shared/JobFunnel.Messaging/JobFunnel.Messaging.csproj src/shared/JobFunnel.Messaging/
COPY src/shared/JobFunnel.Telemetry/JobFunnel.Telemetry.csproj src/shared/JobFunnel.Telemetry/
COPY src/dashboard/JobFunnel.Dashboard.Domain/JobFunnel.Dashboard.Domain.csproj src/dashboard/JobFunnel.Dashboard.Domain/
COPY src/dashboard/JobFunnel.Dashboard.Api/JobFunnel.Dashboard.Api.csproj src/dashboard/JobFunnel.Dashboard.Api/
RUN dotnet restore src/dashboard/JobFunnel.Dashboard.Api/JobFunnel.Dashboard.Api.csproj

# The analyzer settings, as in CI.
COPY .editorconfig ./
COPY src/shared/ src/shared/
COPY src/dashboard/ src/dashboard/
RUN dotnet publish src/dashboard/JobFunnel.Dashboard.Api/JobFunnel.Dashboard.Api.csproj \
    --no-restore --configuration Release --output /app -p:UseAppHost=false

# Chiseled: no shell and no package manager, so little for a scanner to flag or an intruder to use.
# The extra variant adds ICU and time zone data, as in the Funnel and Catalog images, so culture-aware text and
# dates behave as in the tests.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /app .

# The base image's non-root user, by number, so Kubernetes can verify runAsNonRoot.
USER 1654
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobFunnel.Dashboard.Api.dll"]
