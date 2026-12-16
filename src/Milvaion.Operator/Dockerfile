# Milvaion Kubernetes operator. Build from the repository root:
#   docker build -f src/Milvaion.Operator/Dockerfile -t milvasoft/milvaion-operator:local .
#
# The image carries the milvaion CLI (tools/milvaion-cli): the operator applies MilvaionJob and MilvaionWorkflow
# resources with `milvaion apply`, so they are planned exactly like the YAML files of the CLI.

# milvaion CLI, a static binary.
FROM golang:1.25-alpine AS cli
ARG CLI_VERSION=operator
WORKDIR /src
COPY ["tools/milvaion-cli/go.mod", "tools/milvaion-cli/go.sum", "./"]
RUN go mod download
COPY ["tools/milvaion-cli/", "./"]
RUN CGO_ENABLED=0 go build -trimpath -ldflags "-s -w -X main.version=${CLI_VERSION}" -o /out/milvaion .

# Operator.
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/Milvaion.Version.props", "./"]
COPY ["src/Milvaion.Operator/Milvaion.Operator.csproj", "Milvaion.Operator/"]
RUN dotnet restore "Milvaion.Operator/Milvaion.Operator.csproj"
COPY ["src/Milvaion.Operator/", "Milvaion.Operator/"]
WORKDIR /src/Milvaion.Operator
RUN dotnet publish "Milvaion.Operator.csproj" -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:11.0-resolute AS final
RUN groupadd -r -g 999 milvaion && useradd -r -u 999 -g milvaion milvaion
WORKDIR /app
COPY --from=build /app/publish .
COPY --from=cli /out/milvaion /usr/local/bin/milvaion
USER milvaion
ENV Operator__CliPath=/usr/local/bin/milvaion \
    Operator__LiveFile=/tmp/live \
    DOTNET_gcServer=0

# The reconcile loop rewrites /tmp/live at least every 15 seconds.
HEALTHCHECK --interval=30s --timeout=3s --start-period=30s --retries=3 \
    CMD [ -n "$(find /tmp/live -mmin -2 2>/dev/null)" ] || exit 1

ENTRYPOINT ["dotnet", "Milvaion.Operator.dll"]
