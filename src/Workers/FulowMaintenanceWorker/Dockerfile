# FulowMaintenanceWorker Dockerfile - Optimized Multi-stage Build
# Base runtime image (use regular image instead of chiseled)
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute AS base

# Install required libraries for PostgreSQL and RabbitMQ
RUN apt-get update && apt-get install -y \
    libgssapi-krb5-2 \
    procps \
    && rm -rf /var/lib/apt/lists/*

# Create non-root user
RUN groupadd -r fulow && useradd -r -g fulow fulow

WORKDIR /app

# Build stage
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Copy project files for restore (layer caching optimization)
COPY ["src/Fulow.Version.props", "./"]
COPY ["src/Sdk/Milvasoft.Fulow.Sdk/Milvasoft.Fulow.Sdk.csproj", "Sdk/Milvasoft.Fulow.Sdk/"]
COPY ["src/Sdk/Milvasoft.Fulow.Sdk.Worker/Milvasoft.Fulow.Sdk.Worker.csproj", "Sdk/Milvasoft.Fulow.Sdk.Worker/"]
COPY ["src/Workers/FulowMaintenanceWorker/FulowMaintenanceWorker.csproj", "Workers/FulowMaintenanceWorker/"]

# Restore dependencies
RUN dotnet restore "Workers/FulowMaintenanceWorker/FulowMaintenanceWorker.csproj"

# Copy source code
COPY ["src/Sdk/Milvasoft.Fulow.Sdk/", "Sdk/Milvasoft.Fulow.Sdk/"]
COPY ["src/Sdk/Milvasoft.Fulow.Sdk.Worker/", "Sdk/Milvasoft.Fulow.Sdk.Worker/"]
COPY ["src/Workers/FulowMaintenanceWorker/", "Workers/FulowMaintenanceWorker/"]

# Build and publish in one step (simpler and avoids path issues)
WORKDIR "/src/Workers/FulowMaintenanceWorker"
RUN dotnet publish "FulowMaintenanceWorker.csproj" \
    -c $BUILD_CONFIGURATION \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

# Final runtime stage
FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .

# Change ownership to non-root user
RUN chown -R fulow:fulow /app

# Switch to non-root user
USER fulow

# Health check: the SDK's FileHealthCheckBackgroundService rewrites Worker:HealthCheck:LiveFilePath
# (default /tmp/live) every IntervalSeconds while RabbitMQ/Redis are reachable. A process that is
# alive but never finished starting (or lost its connections) does not refresh it and is reported unhealthy.
HEALTHCHECK --interval=30s --timeout=3s --start-period=60s --retries=3 \
    CMD [ -n "$(find /tmp/live -mmin -2 2>/dev/null)" ] || exit 1

# Entry point
ENTRYPOINT ["dotnet", "FulowMaintenanceWorker.dll"]
