# The Reminders function's image (ADR 0012), on AWS's base image for the .NET 10 Lambda runtime.
# Built from the repository root, which holds the shared build settings:
#   docker build -f src/reminders/JobFunnel.Reminders/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/reminders/JobFunnel.Reminders/JobFunnel.Reminders.csproj src/reminders/JobFunnel.Reminders/
RUN dotnet restore src/reminders/JobFunnel.Reminders/JobFunnel.Reminders.csproj

COPY .editorconfig ./
COPY src/reminders/ src/reminders/
RUN dotnet publish src/reminders/JobFunnel.Reminders/JobFunnel.Reminders.csproj \
    --no-restore --configuration Release --output /app

FROM public.ecr.aws/lambda/dotnet:10 AS runtime
# AWS rebuilds the base image less often than Amazon Linux fixes its packages: take the fixes, so
# the image carries no vulnerability that has one. Amazon Linux 2023 locks the repositories to the
# image's own release, where the fixes are not, so the upgrade reads the latest release's.
RUN if command -v dnf >/dev/null; then dnf -y --releasever=latest upgrade --refresh && dnf clean all; \
    else microdnf -y --releasever=latest upgrade --refresh && microdnf clean all; fi
COPY --from=build /app ${LAMBDA_TASK_ROOT}

# Lambda runs the image as a user of its own, not root.
USER 1000
CMD ["JobFunnel.Reminders::JobFunnel.Reminders.ReminderFunction::HandleAsync"]
