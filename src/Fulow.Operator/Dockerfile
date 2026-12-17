# Fulow Kubernetes operator. Build from the repository root:
#   docker build -f src/Fulow.Operator/Dockerfile -t milvasoft/fulow-operator:local .
#
# The image carries the fulow CLI (tools/fulow-cli): the operator applies FulowJob and FulowWorkflow
# resources with `fulow apply`, so they are planned exactly like the YAML files of the CLI.

# fulow CLI, a static binary.
FROM golang:1.25-alpine AS cli
ARG CLI_VERSION=operator
WORKDIR /src
COPY ["tools/fulow-cli/go.mod", "tools/fulow-cli/go.sum", "./"]
RUN go mod download
COPY ["tools/fulow-cli/", "./"]
RUN CGO_ENABLED=0 go build -trimpath -ldflags "-s -w -X main.version=${CLI_VERSION}" -o /out/fulow .

# Operator.
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/Fulow.Version.props", "./"]
COPY ["src/Fulow.Operator/Fulow.Operator.csproj", "Fulow.Operator/"]
RUN dotnet restore "Fulow.Operator/Fulow.Operator.csproj"
COPY ["src/Fulow.Operator/", "Fulow.Operator/"]
WORKDIR /src/Fulow.Operator
RUN dotnet publish "Fulow.Operator.csproj" -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:11.0-resolute AS final
RUN groupadd -r -g 999 fulow && useradd -r -u 999 -g fulow fulow
WORKDIR /app
COPY --from=build /app/publish .
COPY --from=cli /out/fulow /usr/local/bin/fulow
USER fulow
ENV Operator__CliPath=/usr/local/bin/fulow \
    Operator__LiveFile=/tmp/live \
    DOTNET_gcServer=0

# The reconcile loop rewrites /tmp/live at least every 15 seconds.
HEALTHCHECK --interval=30s --timeout=3s --start-period=30s --retries=3 \
    CMD [ -n "$(find /tmp/live -mmin -2 2>/dev/null)" ] || exit 1

ENTRYPOINT ["dotnet", "Fulow.Operator.dll"]
