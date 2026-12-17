# The chaos worker of the failure-injection suite, as a container for the recorded demo.
# Build from the repository root: docker build -f tools/chaos-demo/worker.Dockerfile -t fulow-chaos-demo/worker:local .
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
WORKDIR /src

COPY ["src/Fulow.Version.props", "src/"]
COPY ["src/Sdk/Milvasoft.Fulow.Sdk/Milvasoft.Fulow.Sdk.csproj", "src/Sdk/Milvasoft.Fulow.Sdk/"]
COPY ["src/Sdk/Milvasoft.Fulow.Sdk.Worker/Milvasoft.Fulow.Sdk.Worker.csproj", "src/Sdk/Milvasoft.Fulow.Sdk.Worker/"]
COPY ["tests/Fulow.ChaosTests.Worker/Fulow.ChaosTests.Worker.csproj", "tests/Fulow.ChaosTests.Worker/"]
RUN dotnet restore "tests/Fulow.ChaosTests.Worker/Fulow.ChaosTests.Worker.csproj"

COPY ["src/Sdk/Milvasoft.Fulow.Sdk/", "src/Sdk/Milvasoft.Fulow.Sdk/"]
COPY ["src/Sdk/Milvasoft.Fulow.Sdk.Worker/", "src/Sdk/Milvasoft.Fulow.Sdk.Worker/"]
COPY ["tests/Fulow.ChaosTests.Worker/", "tests/Fulow.ChaosTests.Worker/"]
RUN dotnet publish "tests/Fulow.ChaosTests.Worker/Fulow.ChaosTests.Worker.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Fulow.ChaosTests.Worker.dll"]
