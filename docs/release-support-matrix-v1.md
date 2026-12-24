# NetMetric 1.1.0 stable support matrix

**Release target:** 1.1.0
**Package count:** 92
**Release status:** candidate; the stable commitments take effect when the packages are published.

## Framework and host platforms

All packages target `net10.0`. The supported .NET version is therefore .NET 10; no .NET 8 or
.NET 9 assets are shipped. The support window follows the .NET 10 support policy and ends when
either .NET 10 or the host operating system leaves support. .NET 10 LTS is currently supported
through November 13, 2028 ([.NET release support policy](https://learn.microsoft.com/dotnet/core/releases-and-support)).

The package suite is validated on these runtime identifiers:

| Operating system | x64 | ARM64 |
|---|---|---|
| Linux | `linux-x64` | `linux-arm64` |
| Windows | `win-x64` | `win-arm64` |
| macOS | `osx-x64` | `osx-arm64` |

This is the architecture support set for the 1.0 package line. OS versions must also be supported
by .NET 10 and the operating-system vendor. The package APIs are managed .NET libraries; native
runtime requirements and collectors that cannot return data on a particular host are listed below.
No x86 runtime identifier is supported by this release.

## Package inventory

Every package below is included in the 1.1.0 stable release and shares the `net10.0` framework
target. Abstractions and DependencyInjection packages inherit the platform and service requirements
of their corresponding implementation package.

| Package family | Stable package IDs |
|---|---|
| Core | `NetMetric`, `NetMetric.Abstractions`, `NetMetric.DependencyInjection` |
| Host and framework instrumentation | `NetMetric.AspNetCore`, `NetMetric.AspNetCore.DependencyInjection`, `NetMetric.Grpc`, `NetMetric.Grpc.DependencyInjection`, `NetMetric.HttpClient`, `NetMetric.HttpClient.DependencyInjection`, `NetMetric.IIS`, `NetMetric.IIS.DependencyInjection`, `NetMetric.Kestrel`, `NetMetric.Kestrel.DependencyInjection`, `NetMetric.Quic`, `NetMetric.Quic.DependencyInjection`, `NetMetric.SignalR`, `NetMetric.SignalR.Abstractions`, `NetMetric.SignalR.DependencyInjection` |
| Runtime and system collectors | `NetMetric.CPU`, `NetMetric.CPU.DependencyInjection`, `NetMetric.Certificates`, `NetMetric.Certificates.Abstractions`, `NetMetric.Certificates.DependencyInjection`, `NetMetric.DNS`, `NetMetric.DNS.DependencyInjection`, `NetMetric.GC`, `NetMetric.GC.DependencyInjection`, `NetMetric.Memory`, `NetMetric.Memory.DependencyInjection`, `NetMetric.Network`, `NetMetric.Network.DependencyInjection`, `NetMetric.Process`, `NetMetric.Process.Abstractions`, `NetMetric.Process.DependencyInjection`, `NetMetric.SystemIO`, `NetMetric.SystemIO.Abstractions`, `NetMetric.SystemIO.DependencyInjection`, `NetMetric.SystemIO.Linux`, `NetMetric.SystemIO.MacOS`, `NetMetric.SystemIO.Windows`, `NetMetric.Timer`, `NetMetric.Timer.AspNetCore`, `NetMetric.Timer.AspNetCore.DependencyInjection`, `NetMetric.Timer.DependencyInjection`, `NetMetric.Timer.Http`, `NetMetric.Timer.Http.DependencyInjection` |
| Service integrations | `NetMetric.AWS`, `NetMetric.AWS.Abstractions`, `NetMetric.AWS.DependencyInjection`, `NetMetric.Azure`, `NetMetric.Azure.Abstractions`, `NetMetric.Azure.DependencyInjection`, `NetMetric.Db`, `NetMetric.Db.Abstractions`, `NetMetric.Db.DependencyInjection`, `NetMetric.Db.EntityFrameworkCore`, `NetMetric.Db.Npgsql`, `NetMetric.Db.SqlClient`, `NetMetric.Kafka`, `NetMetric.Kafka.Abstractions`, `NetMetric.Kafka.DependencyInjection`, `NetMetric.RabbitMQ`, `NetMetric.RabbitMQ.Abstractions`, `NetMetric.RabbitMQ.DependencyInjection`, `NetMetric.Redis`, `NetMetric.Redis.Abstractions`, `NetMetric.Redis.DependencyInjection` |
| Exporters and telemetry bridges | `NetMetric.Export`, `NetMetric.Export.AzureMonitor`, `NetMetric.Export.AzureMonitor.Abstractions`, `NetMetric.Export.AzureMonitor.DependencyInjection`, `NetMetric.Export.CloudWatch`, `NetMetric.Export.CloudWatch.DependencyInjection`, `NetMetric.Export.DependencyInjection`, `NetMetric.Export.Elastic`, `NetMetric.Export.Elastic.Abstractions`, `NetMetric.Export.Elastic.DependencyInjection`, `NetMetric.Export.EventCounters`, `NetMetric.Export.EventCounters.DependencyInjection`, `NetMetric.Export.InfluxDB`, `NetMetric.Export.InfluxDB.DependencyInjection`, `NetMetric.Export.JsonConsole`, `NetMetric.Export.JsonConsole.Abstractions`, `NetMetric.Export.JsonConsole.DependencyInjection`, `NetMetric.Export.Prometheus`, `NetMetric.Export.Prometheus.AspNetCore`, `NetMetric.Export.Prometheus.DependencyInjection`, `NetMetric.Export.Stackdriver`, `NetMetric.Export.Stackdriver.DependencyInjection`, `NetMetric.OpenTelemetryBridge`, `NetMetric.OpenTelemetryBridge.Abstractions`, `NetMetric.OpenTelemetryBridge.DependencyInjection` |

## Platform-specific behavior and external requirements

| Packages | Supported behavior and requirements |
|---|---|
| `NetMetric.IIS`, `NetMetric.IIS.DependencyInjection` | Windows only. IIS metrics require an ASP.NET Core application hosted in-process by IIS and the corresponding IIS/ASP.NET Core Module events. On other operating systems the IIS listener does not start. |
| `NetMetric.SystemIO.Linux` | Linux only; reads process and system I/O counters from `/proc` and `/sys` when available and readable. |
| `NetMetric.SystemIO.MacOS` | macOS only; uses the macOS process I/O APIs. |
| `NetMetric.SystemIO.Windows` | Windows only; uses Windows process and system I/O APIs. |
| `NetMetric.SystemIO`, `NetMetric.SystemIO.Abstractions`, `NetMetric.SystemIO.DependencyInjection` | Cross-platform contract and registration packages. The DependencyInjection package selects the OS-specific reader for Linux, macOS, or Windows. |
| `NetMetric.CPU`, `NetMetric.Memory`, `NetMetric.Process` and their DependencyInjection packages | General collectors support the six runtime identifiers above. Individual signals depend on OS APIs, process permissions, CPU architecture, cgroups, or hardware sensor availability; unsupported signals may be absent or report an unsupported/error status. |
| `NetMetric.Quic`, `NetMetric.Quic.DependencyInjection` | QUIC diagnostics require `System.Net.Quic` and an MsQuic runtime supported by the host OS and architecture. Event counters depend on the runtime transport emitting them. |
| `NetMetric.Db.*` | Requires the corresponding ADO.NET, Entity Framework Core, Npgsql, or Microsoft.Data.SqlClient provider and an application configured to use it. Database availability is required only for live collection. |
| `NetMetric.Kafka*`, `NetMetric.RabbitMQ*`, `NetMetric.Redis*` | Requires the matching client library and broker/cache service. RabbitMQ queue and consumer-rate collectors additionally need the management API; publish-confirm latency needs publishing to be instrumented. |
| `NetMetric.Azure*`, `NetMetric.AWS*`, `NetMetric.Export.AzureMonitor*`, `NetMetric.Export.CloudWatch*`, `NetMetric.Export.Stackdriver*` | Requires the selected provider SDK, a reachable service endpoint, and credentials with the required permissions. Cloud services are not required to restore or build these packages. |
| `NetMetric.Export.Elastic*`, `NetMetric.Export.InfluxDB*`, `NetMetric.Export.Prometheus*`, `NetMetric.OpenTelemetryBridge*` | Export destinations require a configured endpoint/receiver. The Prometheus ASP.NET Core package requires ASP.NET Core hosting. The OpenTelemetry bridge requires compatible OpenTelemetry packages and an OTLP receiver for export. |
| `NetMetric.AspNetCore*`, `NetMetric.Grpc*`, `NetMetric.HttpClient*`, `NetMetric.Kestrel*`, `NetMetric.SignalR*`, `NetMetric.Timer.AspNetCore*`, `NetMetric.Timer.Http*` | Requires the corresponding .NET hosting, HTTP, gRPC, SignalR, or ASP.NET Core APIs. These dependencies are declared by each package and are checked through the package consumer build. |

Backend services are integration-test dependencies rather than NuGet restore dependencies. CI runs
the RabbitMQ, PostgreSQL, Redis, and Kafka integration suite on Linux x64; the general unit suite,
package restore/build, and trim/AOT consumer checks run on all six OS/architecture combinations.

## Stable API and metric contracts

The stable NuGet API contract begins with the public API shipped in the 1.1.0 package set. CI
compares the candidate against the published `1.0.1-preview` package for every package ID. After
1.1.0 is published, update [`eng/stable-api-baseline.txt`](../eng/stable-api-baseline.txt) to `1.1.0` so subsequent CI runs
compare against the stable contract.

The API compatibility check permits additive APIs, but rejects removal or incompatible changes to
published APIs and parameter names. Stable metric IDs, kinds, units, and tag keys are recorded in
the [version 1 metrics catalog](metrics/catalog-v1.md). A breaking API or metric contract change
requires a major version and a migration note.
