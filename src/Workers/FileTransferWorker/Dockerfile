# FileTransferWorker Dockerfile - Optimized Multi-stage Build
# Base runtime image (use regular image instead of chiseled)
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute AS base

# Install required libraries for RabbitMQ
RUN apt-get update && apt-get install -y \
    libgssapi-krb5-2 \
    procps \
    && rm -rf /var/lib/apt/lists/*

# Create non-root user
RUN groupadd -r milvaion && useradd -r -g milvaion milvaion

WORKDIR /app

# Build stage
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Copy project files for restore (layer caching optimization)
COPY ["src/Milvaion.Version.props", "./"]
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk/Milvasoft.Milvaion.Sdk.csproj", "Sdk/Milvasoft.Milvaion.Sdk/"]
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk.Worker/Milvasoft.Milvaion.Sdk.Worker.csproj", "Sdk/Milvasoft.Milvaion.Sdk.Worker/"]
COPY ["src/Workers/FileTransferWorker/FileTransferWorker.csproj", "Workers/FileTransferWorker/"]

# Restore dependencies
RUN dotnet restore "Workers/FileTransferWorker/FileTransferWorker.csproj"

# Copy source code
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk/", "Sdk/Milvasoft.Milvaion.Sdk/"]
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk.Worker/", "Sdk/Milvasoft.Milvaion.Sdk.Worker/"]
COPY ["src/Workers/FileTransferWorker/", "Workers/FileTransferWorker/"]

# Build and publish in one step (simpler and avoids path issues)
WORKDIR "/src/Workers/FileTransferWorker"
RUN dotnet publish "FileTransferWorker.csproj" \
    -c $BUILD_CONFIGURATION \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

# Final runtime stage
FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .

# Workspaces (FileTransferWorker:WorkingDirectory). Mount a volume here, shared by all instances when the steps of one
# workflow can land on different instances.
RUN mkdir -p /app/workspaces

# Change ownership to non-root user
RUN chown -R milvaion:milvaion /app

VOLUME ["/app/workspaces"]

# Switch to non-root user
USER milvaion

# Health check: the SDK's FileHealthCheckBackgroundService rewrites Worker:HealthCheck:LiveFilePath
# (default /tmp/live) every IntervalSeconds while RabbitMQ/Redis are reachable. A process that is
# alive but never finished starting (or lost its connections) does not refresh it and is reported unhealthy.
HEALTHCHECK --interval=30s --timeout=3s --start-period=60s --retries=3 \
    CMD [ -n "$(find /tmp/live -mmin -2 2>/dev/null)" ] || exit 1

# Entry point
ENTRYPOINT ["dotnet", "FileTransferWorker.dll"]
