# The chaos worker of the failure-injection suite, as a container for the recorded demo.
# Build from the repository root: docker build -f tools/chaos-demo/worker.Dockerfile -t milvaion-chaos-demo/worker:local .
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
WORKDIR /src

COPY ["src/Milvaion.Version.props", "src/"]
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk/Milvasoft.Milvaion.Sdk.csproj", "src/Sdk/Milvasoft.Milvaion.Sdk/"]
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk.Worker/Milvasoft.Milvaion.Sdk.Worker.csproj", "src/Sdk/Milvasoft.Milvaion.Sdk.Worker/"]
COPY ["tests/Milvaion.ChaosTests.Worker/Milvaion.ChaosTests.Worker.csproj", "tests/Milvaion.ChaosTests.Worker/"]
RUN dotnet restore "tests/Milvaion.ChaosTests.Worker/Milvaion.ChaosTests.Worker.csproj"

COPY ["src/Sdk/Milvasoft.Milvaion.Sdk/", "src/Sdk/Milvasoft.Milvaion.Sdk/"]
COPY ["src/Sdk/Milvasoft.Milvaion.Sdk.Worker/", "src/Sdk/Milvasoft.Milvaion.Sdk.Worker/"]
COPY ["tests/Milvaion.ChaosTests.Worker/", "tests/Milvaion.ChaosTests.Worker/"]
RUN dotnet publish "tests/Milvaion.ChaosTests.Worker/Milvaion.ChaosTests.Worker.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Milvaion.ChaosTests.Worker.dll"]
