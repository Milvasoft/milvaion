Fulow Worker Templates
  

  
[![license](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](https://github.com/Milvasoft/Fulow/blob/master/LICENSE) 
[![NuGet](https://img.shields.io/nuget/v/Milvasoft.Templates.Fulow)](https://github.com/Milvasoft/fulow)   
[![NuGet](https://img.shields.io/nuget/dt/Milvasoft.Templates.Fulow)](https://www.nuget.org/packages/Milvasoft.Templates.Fulow/)

This package contains project templates for creating Fulow Workers.

![milva-bird](https://user-images.githubusercontent.com/13048645/141461853-dbacad32-2150-4276-a848-45b81f2eeeb2.jpg)

# Templates

## Console Worker Template
**Short Name:** `fulow-worker`

A console-based worker for executing scheduled jobs in background processes.

### Features
- Background console application
- Job discovery and auto-registration
- RabbitMQ job consumer
- Redis integration for cancellation signals
- Offline resilience with outbox pattern
- Docker support

### Usage
```bash
dotnet new fulow-worker -n MyWorker
```

## API Worker Template
**Short Name:** `fulow-api-worker`

An ASP.NET Core Web API worker with REST endpoints for monitoring and management.

### Features
- All Console Worker features
- Built-in REST API endpoints
- Health check endpoint
- Offline storage statistics endpoint
- OpenAPI/Swagger support
- Easy to add custom endpoints

### Usage
```bash
dotnet new fulow-api-worker -n MyApiWorker
```

# Installation

Install the template package:

```bash
dotnet new install Milvasoft.Templates.Fulow
```

# Available Templates

After installation, you'll see both templates:

```bash
dotnet new list fulow

Template Name            Short Name             Language  Tags
-----------------------  ---------------------  --------  -----------------------
Fulow Console Worker  fulow-worker        [C#]      Console/Worker/Fulow
Fulow Api Worker      fulow-api-worker    [C#]      Api/Worker/Fulow
```

# Quick Start

## Create a Console Worker

```bash
# Create new console worker
dotnet new fulow-worker -n EmailWorker

# Navigate to project
cd EmailWorker

# Run the worker
dotnet run
```

## Create an API Worker

```bash
# Create new API worker
dotnet new fulow-api-worker -n ReportWorker

# Navigate to project
cd ReportWorker

# Run the API worker
dotnet run

# Access API at http://localhost:5000
# Check storage stats: http://localhost:5000/offline-storage-stats
```

# Template Options

Both templates support the following options:

## Framework Selection
```bash
# Use .NET 11.0 (default and only supported framework)
dotnet new fulow-worker -n MyWorker --Framework net11.0
```

## Nullable Context
```bash
# Enable nullable (default: disable)
dotnet new fulow-worker -n MyWorker --Nullable enable

# Disable nullable
dotnet new fulow-worker -n MyWorker --Nullable disable
```

# Configuration

Both templates use the same configuration structure in `appsettings.json`:

```json
{
  "Worker": {
    "WorkerId": "my-worker",
    "MaxParallelJobs": 128,
    "RabbitMQ": {
      "Host": "localhost",
      "Port": 5672,
      "Username": "guest",
      "Password": "guest"
    },
    "Redis": {
      "ConnectionString": "localhost:6379"
    },
    "Heartbeat": {
      "Enabled": true,
      "IntervalSeconds": 30
    },
    "OfflineResilience": {
      "Enabled": true,
      "LocalStoragePath": "./worker_data"
    }
  },
  "JobConsumers": {
    "SimpleJob": {
      "ConsumerId": "simple-consumer",
      "MaxParallelJobs": 32,
      "ExecutionTimeoutSeconds": 120,
      "MaxRetries": 3
    }
  }
}
```

# Adding Jobs

Create a new job class implementing `IAsyncJob`:

```csharp
using Milvasoft.Fulow.Sdk.Worker.Abstractions;

public class MyJob : IAsyncJob
{
    public async Task ExecuteAsync(IJobContext context)
    {
        context.LogInformation("Job started!");
        
        // Your business logic here
        await Task.Delay(1000, context.CancellationToken);
        
        context.LogInformation("Job completed!");
    }
}
```

Add configuration to `appsettings.json`:

```json
{
  "JobConsumers": {
    "MyJob": {
      "ConsumerId": "my-consumer",
      "MaxParallelJobs": 10,
      "ExecutionTimeoutSeconds": 300,
      "MaxRetries": 3
    }
  }
}
```

# Docker Support

Both templates include Dockerfile:

```bash
# Build image
docker build -t my-worker .

# Run container
docker run -d \
  --name my-worker \
  --network fulow-network \
  -e Worker__WorkerId=worker-01 \
  -e Worker__RabbitMQ__Host=rabbitmq \
  my-worker
```

# API Worker Endpoints

The API Worker template includes these endpoints:

## Storage Statistics
```
GET /offline-storage-stats
```

Returns information about pending logs and status updates.

## OpenAPI
```
GET /openapi/v1.json
```

OpenAPI specification (in Development mode).

# Uninstall

To uninstall the templates:

```bash
dotnet new uninstall Milvasoft.Templates.Fulow
```

# Documentation

- [Fulow Documentation](https://github.com/Milvasoft/fulow)
- [Worker SDK Guide](https://www.nuget.org/packages/Milvasoft.Fulow.Sdk.Worker)
- [.NET Templates](https://learn.microsoft.com/en-us/dotnet/core/tools/custom-templates)

# Support

- ?? [Report Issues](https://github.com/Milvasoft/Fulow/issues)
- ?? [Discussions](https://github.com/Milvasoft/Fulow/discussions)
- ?? Email: support@milvasoft.com

# License

Licensed under the [Apache License 2.0](https://github.com/Milvasoft/fulow/blob/master/LICENSE).

---

**Built with love by [Milvasoft](https://milvasoft.com)**
