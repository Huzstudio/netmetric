
<p align="center">
  <img src="./netmetric_logo_256.png" alt="NetMetric logo" width="120" />
  <a href="https://github.com/Huzstudio">
    <img src="./logo-huzstudio.svg" alt="Huz Studio logo" width="120" />
  </a>
</p>

<h1 align="center">NetMetric</h1>

<p align="center">
  An open-source project by <a href="https://github.com/Huzstudio">Huz Studio</a>.
</p>

<p align="center">
  <strong>Modular metrics collection and observability for .NET applications.</strong>
</p>

<p align="center">
  A flexible, extensible, and tag-based metrics collection library designed for modern .NET applications, infrastructure, and distributed systems.
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/NetMetric/">
    <img src="https://img.shields.io/nuget/v/NetMetric?style=flat-square&label=NuGet" alt="NuGet Version" />
  </a>
  <a href="https://www.nuget.org/packages/NetMetric/">
    <img src="https://img.shields.io/nuget/dt/NetMetric?style=flat-square&label=Downloads" alt="NuGet Downloads" />
  </a>
  <a href="./LICENSE">
    <img src="https://img.shields.io/badge/License-Apache%202.0-blue?style=flat-square" alt="License" />
  </a>
  <img src="https://img.shields.io/badge/Language-C%23-512BD4?style=flat-square" alt="CSharp" />
  <img src="https://img.shields.io/badge/Established-2023-64748b?style=flat-square" alt="Established" />
</p>

<p align="center">
  <a href="./docs/quickstart.md">Documentation</a> ·
  <a href="https://www.nuget.org/packages/NetMetric/">NuGet</a> ·
  <a href="https://github.com/Huzstudio/netmetric/issues">Report an Issue</a>
</p>

---

## Table of Contents

- [Overview](#overview)
- [Key Features](#key-features)
- [Ecosystem](#ecosystem)
- [Architecture](#architecture)
- [Installation](#installation)
- [Use Cases](#use-cases)
- [Documentation](#documentation)
- [NuGet Packages](#nuget-packages)
- [Contributing](#contributing)
- [License](#license)
- [Author](#author)

## Overview

NetMetric is an open-source, modular, and tag-based metrics collection library for the .NET ecosystem.

It provides a unified approach to application instrumentation, system monitoring, and metrics collection across application, infrastructure, database, cloud, and messaging components.

Berkay Huz began developing NetMetric in 2023 with a focus on modular software architecture, extensibility, separation of concerns, and integration with the .NET ecosystem. Huz Studio now develops and maintains the project.

This source tree targets .NET 10 LTS. The SDK version is pinned in [global.json](global.json). See the [examples](./examples/README.md) for build commands and a first-metric smoke test.

Rather than requiring applications to depend on a single monitoring stack, NetMetric is organized into independent packages that allow developers to select the components relevant to their requirements.

## Key Features

- **Modular Architecture** — Independent packages organized around specific responsibilities.
- **Tag-Based Metrics** — Structured metrics collection with contextual tags.
- **Extensibility** — Dedicated abstractions and integration packages.
- **Dependency Injection** — Integration with the .NET dependency injection ecosystem.
- **System Monitoring** — CPU, memory, garbage collection, network, process, DNS, and system I/O metrics.
- **Application Instrumentation** — Integrations for ASP.NET Core, gRPC, HTTP, SignalR, and web servers.
- **Database Monitoring** — Integrations for Entity Framework Core, PostgreSQL, and SQL Server.
- **Messaging Integrations** — Kafka, RabbitMQ, and Redis.
- **Cloud Integrations** — AWS and Microsoft Azure.
- **Multiple Exporters** — Integration with external metrics and monitoring platforms.
- **OpenTelemetry Integration** — Dedicated exporter and bridge packages.
- **Cross-Platform Components** — Platform-specific system I/O packages for Windows, Linux, and macOS.

## Ecosystem

| Category | Technologies and Integrations |
| :--- | :--- |
| Core | Metrics collection, abstractions, dependency injection |
| System Metrics | CPU, Memory, GC, DNS, Network, Process, System I/O |
| Application | ASP.NET Core, Kestrel, IIS, gRPC, SignalR, HttpClient, QUIC |
| Timing | Timer, ASP.NET Core Timer, HTTP Timer |
| Database | Entity Framework Core, PostgreSQL, SQL Server |
| Messaging & Caching | Apache Kafka, RabbitMQ, Redis |
| Cloud | AWS, Microsoft Azure |
| Certificates | Certificate monitoring components |
| Exporters | Prometheus, OpenTelemetry, InfluxDB, Elastic, CloudWatch, Azure Monitor, Stackdriver, EventCounters, JSON Console |
| Platforms | Windows, Linux, macOS |

## Architecture

NetMetric follows a modular package organization that separates core functionality, abstractions, dependency injection, instrumentation, and exporters.

The following diagram illustrates the conceptual organization of the NetMetric ecosystem.

```mermaid
flowchart TD
    A[".NET Applications"] --> B["Application Adapters"]
    C["System & Runtime"] --> D["System Collectors"]
    E["Databases & Messaging"] --> F["Integration Modules"]
    G["Cloud Services"] --> H["Cloud Modules"]

    B --> I["NetMetric Core"]
    D --> I
    F --> I
    H --> I

    J["Abstractions"] --- I
    K["Dependency Injection"] --- I

    I --> L["Exporters"]

    L --> M["Prometheus"]
    L --> N["OpenTelemetry"]
    L --> O["Cloud Monitoring"]
    L --> P["Other Destinations"]
```

### Architectural Principles

| Principle | Description |
| :--- | :--- |
| Modularity | Functionality is organized into focused packages. |
| Separation of Concerns | Core components, integrations, and exporters have distinct responsibilities. |
| Abstraction | Shared contracts provide a foundation for extensibility. |
| Composability | Applications can select packages according to their monitoring requirements. |
| Integration | Dedicated packages support different application and infrastructure technologies. |

## Installation

Install the core package using the .NET CLI:

```bash
dotnet add package NetMetric
```

Install dependency injection support:

```bash
dotnet add package NetMetric.DependencyInjection
```

### Application Monitoring

```bash
dotnet add package NetMetric.AspNetCore
dotnet add package NetMetric.AspNetCore.DependencyInjection
```

### System Monitoring

```bash
dotnet add package NetMetric.CPU
dotnet add package NetMetric.Memory
dotnet add package NetMetric.GC
```

### Database Monitoring

```bash
dotnet add package NetMetric.Db
dotnet add package NetMetric.Db.EntityFrameworkCore
dotnet add package NetMetric.Db.Npgsql
```

### Prometheus Integration

```bash
dotnet add package NetMetric.Export.Prometheus
dotnet add package NetMetric.Export.Prometheus.AspNetCore
dotnet add package NetMetric.Export.Prometheus.DependencyInjection
```

### OpenTelemetry Integration

```bash
dotnet add package NetMetric.OpenTelemetryBridge
dotnet add package NetMetric.OpenTelemetryBridge.DependencyInjection
```

Additional packages can be installed independently according to application requirements.

For configuration, supported framework versions, dependencies, and usage examples, refer to the relevant package documentation.

## Use Cases

NetMetric is designed for metrics collection and observability scenarios such as:

- Monitoring ASP.NET Core applications and backend services.
- Collecting system and runtime metrics.
- Instrumenting HTTP and gRPC communication.
- Monitoring database interactions.
- Collecting metrics from messaging and caching components.
- Integrating application metrics with external monitoring platforms.
- Building custom metrics collection solutions.
- Instrumenting distributed applications.

## Documentation

- [Quickstart](./docs/quickstart.md)
- [Architecture and metric instruments](./docs/architecture.md)
- [Collection and tag configuration](./docs/configuration.md)
- [Modules and platform support](./docs/modules.md)
- [Exporter configuration](./docs/exporters.md)
- [Verification and troubleshooting](./docs/operations.md)
- [Console, Worker, and ASP.NET Core examples](./examples/README.md)

The versioned [metrics catalog](./docs/metrics/catalog-v1.md) records the planned stable metric
contract. The 1.1.0 package set, .NET target, six OS/architecture combinations, and package-specific
requirements are listed in the [support matrix](./docs/release-support-matrix-v1.md). The
[release policy](./docs/release-lifecycle.md) describes lifecycle, API compatibility, and release
gates.

## NuGet Packages

The NetMetric ecosystem consists of packages organized into several functional categories.

Expand a category below to explore its packages.

<details open>
<summary><strong>Core Packages</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric | [View Package](https://www.nuget.org/packages/NetMetric/) |
| NetMetric.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Abstractions/) |
| NetMetric.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.DependencyInjection/) |

</details>

<details>
<summary><strong>System Metrics Extensions</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric.CPU | [View Package](https://www.nuget.org/packages/NetMetric.CPU/) |
| NetMetric.CPU.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.CPU.DependencyInjection/) |
| NetMetric.DNS | [View Package](https://www.nuget.org/packages/NetMetric.DNS/) |
| NetMetric.DNS.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.DNS.DependencyInjection/) |
| NetMetric.GC | [View Package](https://www.nuget.org/packages/NetMetric.GC/) |
| NetMetric.GC.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.GC.DependencyInjection/) |
| NetMetric.Memory | [View Package](https://www.nuget.org/packages/NetMetric.Memory/) |
| NetMetric.Memory.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Memory.DependencyInjection/) |
| NetMetric.Network | [View Package](https://www.nuget.org/packages/NetMetric.Network/) |
| NetMetric.Network.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Network.DependencyInjection/) |
| NetMetric.Process | [View Package](https://www.nuget.org/packages/NetMetric.Process/) |
| NetMetric.Process.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Process.Abstractions/) |
| NetMetric.Process.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Process.DependencyInjection/) |
| NetMetric.SystemIO | [View Package](https://www.nuget.org/packages/NetMetric.SystemIO/) |
| NetMetric.SystemIO.Linux | [View Package](https://www.nuget.org/packages/NetMetric.SystemIO.Linux/) |
| NetMetric.SystemIO.MacOS | [View Package](https://www.nuget.org/packages/NetMetric.SystemIO.MacOS/) |
| NetMetric.SystemIO.Windows | [View Package](https://www.nuget.org/packages/NetMetric.SystemIO.Windows/) |
| NetMetric.SystemIO.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.SystemIO.Abstractions/) |
| NetMetric.SystemIO.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.SystemIO.DependencyInjection/) |
| NetMetric.Timer | [View Package](https://www.nuget.org/packages/NetMetric.Timer/) |
| NetMetric.Timer.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Timer.DependencyInjection/) |
| NetMetric.Timer.AspNetCore | [View Package](https://www.nuget.org/packages/NetMetric.Timer.AspNetCore/) |
| NetMetric.Timer.AspNetCore.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Timer.AspNetCore.DependencyInjection/) |
| NetMetric.Timer.Http | [View Package](https://www.nuget.org/packages/NetMetric.Timer.Http/) |
| NetMetric.Timer.Http.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Timer.Http.DependencyInjection/) |

</details>

<details>
<summary><strong>Adapter Packages</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric.AspNetCore | [View Package](https://www.nuget.org/packages/NetMetric.AspNetCore/) |
| NetMetric.AspNetCore.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.AspNetCore.DependencyInjection/) |
| NetMetric.Grpc | [View Package](https://www.nuget.org/packages/NetMetric.Grpc/) |
| NetMetric.Grpc.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Grpc.DependencyInjection/) |
| NetMetric.HttpClient | [View Package](https://www.nuget.org/packages/NetMetric.HttpClient/) |
| NetMetric.HttpClient.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.HttpClient.DependencyInjection/) |
| NetMetric.IIS | [View Package](https://www.nuget.org/packages/NetMetric.IIS/) |
| NetMetric.IIS.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.IIS.DependencyInjection/) |
| NetMetric.Kestrel | [View Package](https://www.nuget.org/packages/NetMetric.Kestrel/) |
| NetMetric.Kestrel.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Kestrel.DependencyInjection/) |
| NetMetric.Quic | [View Package](https://www.nuget.org/packages/NetMetric.Quic/) |
| NetMetric.Quic.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Quic.DependencyInjection/) |
| NetMetric.SignalR | [View Package](https://www.nuget.org/packages/NetMetric.SignalR/) |
| NetMetric.SignalR.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.SignalR.Abstractions/) |
| NetMetric.SignalR.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.SignalR.DependencyInjection/) |

</details>

<details>
<summary><strong>Cloud Packages</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric.AWS | [View Package](https://www.nuget.org/packages/NetMetric.AWS/) |
| NetMetric.AWS.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.AWS.Abstractions/) |
| NetMetric.AWS.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.AWS.DependencyInjection/) |
| NetMetric.Azure | [View Package](https://www.nuget.org/packages/NetMetric.Azure/) |
| NetMetric.Azure.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Azure.Abstractions/) |
| NetMetric.Azure.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Azure.DependencyInjection/) |
| NetMetric.Certificates | [View Package](https://www.nuget.org/packages/NetMetric.Certificates/) |
| NetMetric.Certificates.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Certificates.Abstractions/) |
| NetMetric.Certificates.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Certificates.DependencyInjection/) |

</details>

<details>
<summary><strong>Database Packages</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric.Db | [View Package](https://www.nuget.org/packages/NetMetric.Db/) |
| NetMetric.Db.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Db.Abstractions/) |
| NetMetric.Db.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Db.DependencyInjection/) |
| NetMetric.Db.EntityFrameworkCore | [View Package](https://www.nuget.org/packages/NetMetric.Db.EntityFrameworkCore/) |
| NetMetric.Db.Npgsql | [View Package](https://www.nuget.org/packages/NetMetric.Db.Npgsql/) |
| NetMetric.Db.SqlClient | [View Package](https://www.nuget.org/packages/NetMetric.Db.SqlClient/) |

</details>

<details>
<summary><strong>Exporter Packages</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric.Export.AzureMonitor | [View Package](https://www.nuget.org/packages/NetMetric.Export.AzureMonitor/) |
| NetMetric.Export.AzureMonitor.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Export.AzureMonitor.Abstractions/) |
| NetMetric.Export.AzureMonitor.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.AzureMonitor.DependencyInjection/) |
| NetMetric.Export.CloudWatch | [View Package](https://www.nuget.org/packages/NetMetric.Export.CloudWatch/) |
| NetMetric.Export.CloudWatch.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.CloudWatch.DependencyInjection/) |
| NetMetric.Export.Elastic | [View Package](https://www.nuget.org/packages/NetMetric.Export.Elastic/) |
| NetMetric.Export.Elastic.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Export.Elastic.Abstractions/) |
| NetMetric.Export.Elastic.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.Elastic.DependencyInjection/) |
| NetMetric.Export.EventCounters | [View Package](https://www.nuget.org/packages/NetMetric.Export.EventCounters/) |
| NetMetric.Export.EventCounters.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.EventCounters.DependencyInjection/) |
| NetMetric.Export.InfluxDB | [View Package](https://www.nuget.org/packages/NetMetric.Export.InfluxDB/) |
| NetMetric.Export.InfluxDB.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.InfluxDB.DependencyInjection/) |
| NetMetric.Export.JsonConsole | [View Package](https://www.nuget.org/packages/NetMetric.Export.JsonConsole/) |
| NetMetric.Export.JsonConsole.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Export.JsonConsole.Abstractions/) |
| NetMetric.Export.JsonConsole.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.JsonConsole.DependencyInjection/) |
| NetMetric.Export.Prometheus | [View Package](https://www.nuget.org/packages/NetMetric.Export.Prometheus/) |
| NetMetric.Export.Prometheus.AspNetCore | [View Package](https://www.nuget.org/packages/NetMetric.Export.Prometheus.AspNetCore/) |
| NetMetric.Export.Prometheus.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.Prometheus.DependencyInjection/) |
| NetMetric.Export.Stackdriver | [View Package](https://www.nuget.org/packages/NetMetric.Export.Stackdriver/) |
| NetMetric.Export.Stackdriver.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.Stackdriver.DependencyInjection/) |
| NetMetric.Export | [View Package](https://www.nuget.org/packages/NetMetric.Export/) |
| NetMetric.Export.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Export.DependencyInjection/) |
| NetMetric.OpenTelemetryBridge | [View Package](https://www.nuget.org/packages/NetMetric.OpenTelemetryBridge/) |
| NetMetric.OpenTelemetryBridge.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.OpenTelemetryBridge.Abstractions/) |
| NetMetric.OpenTelemetryBridge.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.OpenTelemetryBridge.DependencyInjection/) |

</details>

<details>
<summary><strong>Messaging Packages</strong></summary>

<br />

| Package | NuGet |
| :--- | :--- |
| NetMetric.Kafka | [View Package](https://www.nuget.org/packages/NetMetric.Kafka/) |
| NetMetric.Kafka.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Kafka.Abstractions/) |
| NetMetric.Kafka.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Kafka.DependencyInjection/) |
| NetMetric.RabbitMQ | [View Package](https://www.nuget.org/packages/NetMetric.RabbitMQ/) |
| NetMetric.RabbitMQ.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.RabbitMQ.Abstractions/) |
| NetMetric.RabbitMQ.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.RabbitMQ.DependencyInjection/) |
| NetMetric.Redis | [View Package](https://www.nuget.org/packages/NetMetric.Redis/) |
| NetMetric.Redis.Abstractions | [View Package](https://www.nuget.org/packages/NetMetric.Redis.Abstractions/) |
| NetMetric.Redis.DependencyInjection | [View Package](https://www.nuget.org/packages/NetMetric.Redis.DependencyInjection/) |

</details>

## Contributing

The solution and SDK configuration live at the repository root. Library projects are in [src](./src/), tests in [tests](./tests/), runnable samples in [examples](./examples/), and performance benchmarks in [benchmarks](./benchmarks/).

Run these commands from the repository root with the SDK pinned in [global.json](./global.json).

```sh
dotnet restore NetMetric.sln --locked-mode
dotnet build NetMetric.sln -c Release --no-restore
dotnet test NetMetric.sln -c Release --no-build --no-restore --filter 'Category!=BackendIntegration'
dotnet pack NetMetric.sln -c Release --no-build --no-restore -o artifacts/packages
```

See the [release policy](./docs/release-lifecycle.md) for backend integration, API compatibility, and NuGet consumer checks.

Contributions to NetMetric are welcome.

You can contribute by:

- Reporting bugs.
- Suggesting new features and integrations.
- Improving documentation.
- Adding tests.
- Improving existing implementations.
- Submitting pull requests.

### Contribution Workflow

1. Fork the repository.
2. Create a feature branch.
3. Implement your changes.
4. Add or update relevant tests and documentation.
5. Commit your changes.
6. Submit a pull request.

For significant architectural changes or new integrations, please open an issue to discuss the proposed changes before submitting a pull request.

## Support

If you encounter a problem, have a question, or would like to suggest an improvement, please use the GitHub Issues section.

- [Report a Bug](https://github.com/Huzstudio/netmetric/issues)
- [Request a Feature](https://github.com/Huzstudio/netmetric/issues)
- [Documentation](#documentation)

If you find NetMetric useful, consider starring the repository to support the project.

## License

NetMetric is open-source software licensed under the Apache License, Version 2.0.

See the [LICENSE](./LICENSE) file for details.

## Author

**Berkay Huz**

.NET Backend Developer & Open Source Developer

Focused on backend engineering, modular software architecture, distributed systems, and application observability.

- [GitHub](https://github.com/berkayhuz)
- [LinkedIn](https://www.linkedin.com/in/berkayhuz/)

---

<p align="center">
  <strong>NetMetric</strong><br />
  Modular metrics collection for the .NET ecosystem.<br />
  Established in 2023.
</p>

<p align="center">
  <a href="https://github.com/Huzstudio/netmetric">GitHub</a> ·
  <a href="https://www.nuget.org/packages/NetMetric/">NuGet</a> ·
  <a href="./docs/quickstart.md">Documentation</a>
</p>
