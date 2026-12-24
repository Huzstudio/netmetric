# Modules and platform support

## Select packages for your signals

| Area | Packages and signals |
| --- | --- |
| Runtime | `NetMetric.CPU`, `NetMetric.GC`, `NetMetric.Memory`, `NetMetric.Process`, and `NetMetric.SystemIO` collect runtime and system measurements. |
| Networking | `NetMetric.DNS`, `NetMetric.Network`, `NetMetric.HttpClient`, and `NetMetric.Quic` provide network and client instrumentation. |
| Hosting | `NetMetric.AspNetCore`, `NetMetric.Kestrel`, `NetMetric.IIS`, `NetMetric.Grpc`, and `NetMetric.SignalR` cover supported host and protocol signals. |
| Databases | `NetMetric.Db`, `NetMetric.Db.EntityFrameworkCore`, `NetMetric.Db.Npgsql`, and `NetMetric.Db.SqlClient` cover database instrumentation. |
| Messaging and caching | `NetMetric.Kafka`, `NetMetric.RabbitMQ`, and `NetMetric.Redis` require the matching client and a reachable service for live measurements. |
| Cloud | `NetMetric.AWS` and `NetMetric.Azure` provide cloud integration and resource information. |

Find package-specific registration options and the corresponding types in the [package source and XML API documentation](../src/).

## Platform and backend requirements

The .NET 10 package line targets Linux, macOS, and Windows on x64 and ARM64. IIS instrumentation requires Windows and in-process IIS hosting. System I/O readers select the applicable OS implementation. Individual CPU and system measurements depend on OS capabilities and permissions. QUIC requires an available MsQuic runtime and emitted transport events.

RabbitMQ queue and consumer-rate collection requires the management API. Publish confirmation metrics require the publishing path to be instrumented. Database modules need a configured database provider for live measurements. Cloud integrations need valid credentials and access to the target service.

See the [release support matrix](release-support-matrix-v1.md) for per-package requirements and the [metric catalog](metrics/catalog-v1.md) for metric names, types, units, and label contracts.
