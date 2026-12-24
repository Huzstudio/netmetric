# NetMetric metrics catalog — version 1

**Lifecycle:** stable contract for the NetMetric 1.0.0 release target

**Catalog version:** 1

This catalog records the canonical IDs, kinds, units, and built-in tag keys emitted by all NetMetric
collectors and exporter self-diagnostics. The catalog version tracks changes to metric IDs, kinds,
units, and tag keys. It is separate from NuGet package versions. Catalog version 1 is the stable
metrics contract for all packages in the 1.0.0 release target.

The IDs below are NetMetric IDs before exporter-specific name conversion. A multi-gauge parent is a
container; its sibling IDs are the actual samples. Dynamic segments are shown in angle brackets.
Optional collectors and samples appear only when their module options, runtime event source, or
underlying service supplies data. Dynamic segments are part of the ID pattern shown in angle
brackets; tag names are listed as dimensions.

## RabbitMQ ([collectors](../../src/NetMetric.RabbitMQ/Collectors/))

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `rabbitmq.channels` | Multi-gauge parent | — | Holds connection and channel samples. |
| `rabbitmq.connection.health` | Gauge | 1/0 | `status`; may include a short `reason` on error. |
| `rabbitmq.queue.depth` | Multi-gauge parent | — | Holds one queue depth sample per configured queue. |
| `rabbitmq.channels.connection_open` | Gauge sample | 1/0 | `metric=connection_open`. |
| `rabbitmq.channels.channel_max` | Gauge sample | channels | `metric=channel_max`. |
| `rabbitmq.channels.open` | Gauge sample | channels | `metric=open`, `scope=cluster`; requires the Management API client. |
| `rabbitmq.channels.status` | Gauge | 1/0 | `status`; error samples may include `reason`. |
| `rabbitmq.queue.depth.<queue>` | Gauge sample | messages | `queue`; error samples also include `status` and `reason`. |
| `rabbitmq.consumer.rate.<queue>` | Gauge sample | messages/s | `queue`; only available when the management API reports the rate. |
| `rabbitmq.publish.confirm.last_ms` | Gauge | ms | The prefix is configurable; the default is `rabbitmq`. |

## Kafka ([collectors](../../src/NetMetric.Kafka/Collectors/))

Client statistics use the pattern `kafka.<client_type>.<client_id>.<signal>`. The client type and ID
come from the configured statistics source.

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `kafka.<client_type>.<client_id>.tx.rate` | Gauge | messages/s | Configured base tags. |
| `kafka.<client_type>.<client_id>.rx.rate` | Gauge | messages/s | Configured base tags. |
| `kafka.<client_type>.<client_id>.tx.bytes` | Gauge | bytes/s | Configured base tags. |
| `kafka.<client_type>.<client_id>.rx.bytes` | Gauge | bytes/s | Configured base tags. |
| `kafka.<client_type>.<client_id>.queue.depth` | Gauge | items | Configured base tags. |
| `kafka.<client_type>.<client_id>.latency.p50`, `kafka.<client_type>.<client_id>.latency.p95`, `kafka.<client_type>.<client_id>.latency.p99` | Gauge | ms | Percentiles reported by the Kafka client. |
| `kafka.<client_type>.<client_id>.stale` | Gauge | 1/0 | `1` means the last client statistics snapshot is stale. |
| `kafka.<client_type>.<client_id>.retries`, `kafka.<client_type>.<client_id>.errors` | Counter | events | Cumulative retry and error totals. |
| `kafka.consumer.lag` | Gauge sample | messages | `group`, `topic`, `partition`; an empty probe result uses `status=empty`. |

## Redis ([collectors](../../src/NetMetric.Redis/Collectors/))

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `redis.endpoints.discovered_total`, `redis.endpoints.reachable_total` | Gauge | endpoints | Counts discovered and INFO-responsive endpoints. |
| `redis.ping.latency_ms` | Timer | ms | PING round-trip time. |
| `redis.connection.ok` | Gauge | 1/0 | Connection health. |
| `redis.clients.connected` | Gauge | clients | Connected clients across endpoints. |
| `redis.uptime.seconds` | Gauge | seconds | Minimum uptime across endpoints. |
| `redis.mem.used_bytes`, `redis.mem.rss_bytes` | Gauge | bytes | Memory totals across endpoints. |
| `redis.op.latency_ms` | Summary | ms | Quantiles 0.50, 0.90, and 0.99 from `LATENCY LATEST`. |
| `redis.keys.total`, `redis.expires.total` | Gauge sample | keys | `db`, `node`, `role`; emitted under parent `redis.keyspace`. |
| `redis.slowlog.len` | Gauge | entries | Sum of slowlog entries across endpoints; requires the slowlog collector. |
| `redis.collect.duration_ms.<collector>` | Timer | ms | Per-collector collection duration. |
| `redis.collect.errors_total.<collector>` | Gauge | events | Per-collector error count. |
| `redis.collect.last_success_unixtime.<collector>` | Gauge | Unix seconds | Last successful collection time. |
| `redis.collect.last_duration_ms.<collector>` | Gauge | ms | Last collection duration. |

## Database ([module](../../src/NetMetric.Db/Modules/DbMetricsModule.cs))

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `db.client.connections.active` | Gauge | connections | Active connections observed by the instrumentation module. |
| `db.client.query.duration` | Timer | ms | Query duration observations. |
| `db.client.query.errors_total` | Counter | queries | Failed queries. |
| `db.client.pool` | Gauge samples | connections | `pool.name`, `db.system`, and configured default tags. Sibling ID format: `<logical_pool>.<sample>`, where sample is `idle`, `in_use`, `size`, or `max`. Npgsql pool samples require `NpgsqlPoolReader.SamplePool`. |

## .NET runtime GC ([collectors](../../src/NetMetric.GC/Collectors/))

| Canonical ID | Kind | Unit | Notes |
|---|---|---|---|
| `runtime.gc.collections.gen0`, `runtime.gc.collections.gen1`, `runtime.gc.collections.gen2` | Gauge sample | collections | Current total collection counts. |
| `runtime.gc.collections.gen0.total`, `runtime.gc.collections.gen1.total`, `runtime.gc.collections.gen2.total` | Gauge sample | collections | Collection deltas from the runtime event counters. |
| `runtime.gc.heap.total.bytes`, `runtime.gc.heap.size.bytes` | Gauge sample | bytes | Heap size reported by the corresponding collector. |
| `runtime.gc.allocated.total.bytes` | Gauge sample | bytes | Process lifetime allocation total. |
| `runtime.gc.alloc.rate.bytes_per_sec` | Gauge | bytes/s | Allocation rate. |
| `runtime.gc.pause.avg.percent`, `runtime.gc.pause.p95.percent`, `runtime.gc.pause.p99.percent` | Gauge sample | percent | Time in GC. |
| `runtime.gc.pause.duration.avg.ms`, `runtime.gc.pause.duration.p95.ms`, `runtime.gc.pause.duration.p99.ms`, `runtime.gc.pause.duration.max.ms` | Gauge sample | ms | Pause duration statistics; collection depends on runtime event support. |
| `runtime.gc.pause.duration.count` | Gauge sample | observations | Number of pause samples in the current summary. |
| `runtime.gc.memory.heap.size.bytes`, `runtime.gc.memory.fragmented.bytes`, `runtime.gc.memory.total.available.bytes`, `runtime.gc.memory.load.bytes`, `runtime.gc.memory.high_load_threshold.bytes` | Gauge sample | bytes | Values from `GC.GetGCMemoryInfo()`. |
| `runtime.gc.memory.load.ratio` | Gauge sample | ratio | Memory load divided by the high-load threshold. |
| `runtime.gc.server.enabled` | Gauge sample | 1/0 | Current Server GC setting. |
| `runtime.gc.loh.compaction.flag`, `runtime.gc.latency.mode.flag` | Gauge sample | 1/0 | `mode` identifies the current runtime setting. |
| `runtime.gc.pause.bucket`, `runtime.gc.pause.count`, `runtime.gc.pause.sum.percent` | Gauge sample | percent / observations | Histogram siblings; `le` is the bucket upper bound. |
| `runtime.gc.collections`, `runtime.gc.pause`, `runtime.gc.pause.histogram`, `runtime.gc.pause.duration`, `runtime.gc.memory`, `runtime.gc.memory.detailed`, `runtime.gc.flags` | Multi-gauge parent | — | Containers for the sibling samples above. |
| `runtime.gc.alloc.rate.hist`, `runtime.gc.pause.hist`, `runtime.gc.pause.duration.hist` | Histogram | bytes/s, percent, ms | Tumbling 60-second windows. |
| `runtime.gc.heap.growth.rate.hist`, `runtime.gc.heap.shrink.rate.hist` | Histogram | bytes/s | Tumbling 60-second windows. |

## Certificates ([collectors](../../src/NetMetric.Certificates/Collectors/))

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `nm.cert.scan.errors_total` | Counter | errors | Certificate scan errors. |
| `nm.cert.scan.duration_ms` | Summary | ms | Scan duration. |
| `nm.cert.scan.last_scan_unix_seconds` | Gauge | Unix seconds | Time of the last scan. |
| `nm.cert.expiring_snapshot` | Gauge | certificates | Number of certificates nearing expiry. |
| `nm.cert.severity_count.sample` | Gauge sample | certificates | `severity` is `warn`, `crit`, or `expired`; parent is `nm.cert.severity_count`. |
| `nm.cert.days_until_expiry.sample` | Gauge sample | days | `severity`, `thumb`, `subject`, `issuer`, `alg`, `source`, `store`, and `host`; parent is `nm.cert.days_until_expiry`. |
| `nm.cert.days_left_bucket` | Histogram | days | Certificate expiry distribution. |

## CPU, memory, process, and system I/O

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `cpu.system.percent`, `cpu.process.percent` | Gauge | percent | Overall CPU usage; `cpu.process.percent` may identify a process when all-process collection is enabled. |
| `cpu.core.percent` | Gauge sample | percent | Per-core usage; one sample per logical core. |
| `cpu.thread.percent` | Gauge sample | percent | Current process thread usage; one sample per thread. |
| `cpu.cores.logical`, `cpu.process.affinity.count` | Gauge | cores | Logical cores and process affinity count. `status` and `reason` describe unavailable/error results. |
| `cpu.freq.current.mhz`, `cpu.freq.max.mhz` | Gauge sample / Gauge | MHz | Current frequency may be per core; availability depends on OS and hardware. |
| `cpu.load.average` | Gauge sample | load | Platform load averages; emitted values depend on OS support. |
| `cpu.model.info`, `cpu_features_info` | Gauge | 1/0 | Information samples are in tags: `model`, `arch`, `os`, `osPlatform`, and CPU feature names. `status` describes collection state. |
| `cpu.temp.celsius`, `fan.rpm` | Gauge sample | Celsius / rpm | Optional hardware sensor data. Dimensions can include `hwmon`, `sensor`, `label`, `fan`, `device`, `source`, `os`, and `status`. |
| `mem.process.bytes`, `mem.system.bytes` | Gauge sample | bytes | `kind`, `status`, `os`; system memory also uses `scope`, and cgroup samples may use `unlimited`. |
| `gc.info` | Gauge sample | collections / seconds / bytes / percent | `kind` selects `collections`, `collections_per_sec`, `pause.percent`, `heap.size.bytes`, or `heap.fragmented.bytes`; collection samples also use `gen`. |
| `process.cpu.percent` | Gauge | percent | Default prefix is `process`; dimensions include `process.pid` and `process.name`. |
| `process.memory.bytes`, `process.resources.count`, `process.lifecycle` | Gauge sample | bytes / count / seconds | Default prefix is `process`; `kind` selects working set/private/paged bytes, threads/handles, or start time/uptime. |
| `system.io.process.throughput.<direction>`, `system.io.disk.throughput.<direction>` | Gauge sample | bytes/s | `<direction>` is `read` or `write`; tags include `dir` and `status`, and disk samples may identify a device. Readers are OS-specific. |

## DNS, HTTP, hosting, and RPC

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `dns.resolve.duration` | Timer | ms | DNS resolution duration. |
| `dns.resolve.success`, `dns.resolve.failure` | Counter | resolutions | Cumulative successful and failed probes. |
| `dns.resolve.address.family`, `dns.resolver.endpoints`, `dns.resolver.endpoint` | Gauge sample | addresses / endpoints | Breakdown and resolver endpoint samples; values depend on configured hosts and the host resolver. |
| `http.server.request.duration`, `http.server.request.size`, `http.server.response.size` | Histogram | ms / bytes | Request method, status, and protocol dimensions. Request sizes may be unavailable if the body was not buffered. |
| `http.server.requests.total` | Counter | requests | Request method, status, and protocol dimensions. |
| `http.server.duration` | Timer | ms | `NetMetric.Timer.AspNetCore`; dimensions: `route`, `method`, `status`, and `faulted`. The metric ID can be configured. |
| `aspnetcore.stage.duration` | Histogram | ms | `stage` identifies the ASP.NET Core pipeline stage. |
| `http.client.phase.duration` | Histogram | ms | Dimensions include `http.host`, `http.method`, `url.scheme`, and `phase`. |
| `http.client.response.size` | Histogram | bytes | Dimensions: `http.host`, `http.method`, `url.scheme`. |
| `http.client.requests.total` | Counter | requests | Dimensions: `http.host`, `http.method`, `url.scheme`, `http.status_code`. |
| `http.client.redirects.total`, `http.client.retries.total`, `http.client.timeouts.total` | Counter | events | Dimensions: `http.host`, `http.method`, `url.scheme`. |
| `http.client.duration` | Timer | ms | Default ID for `NetMetric.Network` and `NetMetric.Timer.Http`; callers may configure a different ID. `NetMetric.Network` also records `<configured_id>.errors` with a value of 1 for failed requests. |
| `http.client.ttfb`, `http.client.server.timing.<name>`, `http.client.total`, `http.client.transfer` | Timer | ms | Default `NetMetric.Network` ID prefix; `server.timing.<name>` depends on the response header. Dimensions: `method`, `host`, `path`, and, on successful responses, `status`. The prefix is configurable. |
| `http.client.errors` | Timer | ms | Default `NetMetric.Network` ID prefix; records a value of 1 when a request fails. The prefix is configurable. |
| `kestrel.connections.active` | Gauge | connections | `protocol`, `transport`. |
| `kestrel.connections.total`, `kestrel.connection.resets`, `kestrel.connection.errors`, `kestrel.keepalive.timeouts` | Counter | connections / events | `protocol`, `transport`, and where applicable `reason`. |
| `kestrel.tls.handshake.duration` | Histogram | ms | TLS handshake duration. |
| `kestrel.http2.streams.active`, `kestrel.http3.connections.active`, `kestrel.http3.streams.active` | Gauge | streams / connections | HTTP/2 and HTTP/3 active counts. |
| `kestrel.http2.streams.total`, `kestrel.http3.streams.total` | Counter | streams | HTTP/2 and HTTP/3 runtime event counters. |
| `iis.connections.active` | Gauge | connections | Windows IIS in-process events. |
| `iis.connections.total`, `iis.requests.total`, `iis.errors.total`, `iis.listener.faults` | Counter | connections / requests / events | Error samples include a reason dimension. |
| `grpc.server.call.duration` | Histogram | ms | `service`, `method`, `type`, and `code`. |
| `grpc.server.calls.total`, `grpc.server.messages.total`, `grpc.server.errors.total` | Counter | calls / messages / errors | `service`, `method`, `type`, `code`, `direction`, and `exception`. |
| `grpc.server.message.size` | Histogram | bytes | `service`, `method`, `type`, and `direction`. |
| `signalr.connections.active`, `signalr.users.active` | Gauge | connections / users | Dimensions: `hub`, `transport`, and where applicable `scope`. |
| `signalr.connection.duration`, `signalr.negotiation.duration`, `signalr.hub.method.duration` | Histogram | ms | Dimensions include `hub`, `method`, `outcome`, `transport`, and `exception_type`. |
| `signalr.connections.total`, `signalr.disconnects.total`, `signalr.negotiations.total`, `signalr.hub.messages.total`, `signalr.groups.add.total`, `signalr.groups.remove.total`, `signalr.groups.send.total`, `signalr.stream.items.total`, `signalr.errors.total`, `signalr.auth.outcome.total` | Counter | events / messages | Dimensions include `hub`, `method`, `outcome`, `direction`, `transport`, `reason`, `group`, and `policy`. |
| `signalr.message.size` | Histogram | bytes | Optional payload measurement; dimensions include `hub`, `method`, `direction`, and `transport`. |
| `quic.rtt.smoothed.ms`, `quic.cwnd.bytes`, `quic.bytes_in_flight` | Gauge | ms / bytes | Requires QUIC runtime event counters; tags identify source and runtime name. |
| `quic.packets.lost.total`, `quic.datagrams.sent.total`, `quic.datagrams.recv.total`, `quic.streams.opened.total`, `quic.connection.errors.total` | Counter | packets / datagrams / streams / events | Requires QUIC runtime event counters; tags identify source and runtime name. |
| `quic.eventcounter.gauge.<counter>`, `quic.listener.active`, `quic.unknown_counters.total`, `quic.fallback.dropped.total` | Gauge / Counter | source unit / 1/0 / counters / events | Dynamic counter samples use source/name/unit tags and cardinality limits. |

## Azure service metrics and exporter diagnostics

| Canonical ID | Kind | Unit | Tags and notes |
|---|---|---|---|
| `azure.cosmos.request.charge` | Summary | request units | Overall Cosmos charge; requires Cosmos diagnostic data. |
| `azure.cosmos.request.charge.last`, `azure.cosmos.latency.ms` | Gauge sample | RU / ms | Latest charge and latency per container. |
| `azure.cosmos.collect.errors`, `azure.cosmos.collect.last_error_unix` | Gauge | events / Unix seconds | Collector error count and last error time. |
| `azure.servicebus.queue.depth` | Gauge sample | messages | Queue names are dimensions; requires the Service Bus management client. |
| `azure.servicebus.collect.errors`, `azure.servicebus.collect.last_error_unix` | Gauge | events / Unix seconds | Collector error count and last error time. |
| `azure.storage.queue.depth` | Gauge sample | messages | Queue names are dimensions; requires the Storage Queues client. |
| `azure.storage.collect.errors`, `azure.storage.collect.last_error_unix` | Gauge | events / Unix seconds | Collector error count and last error time. |
| `netmetric.series.dropped` | Counter | series | `reason` is `collision` or `budget`; emitted when `MetricOptions.EnableSelfMetrics` is enabled. |
| `netmetric.series.active` | Gauge | series | Active series count when the series budget is enabled. |
| `netmetric.otlp.queue.depth` | Gauge | batches | OpenTelemetry bridge queue depth. |
| `netmetric.otlp.delivery.duration` | Histogram | seconds | OpenTelemetry bridge delivery time. |
| `netmetric.otlp.batches.dropped`, `netmetric.otlp.retries` | Counter | batches / attempts | OpenTelemetry bridge drop and retry totals. |
| `netmetric.push.batches.dropped`, `netmetric.push.retries` | Counter | batches / attempts | Core push-delivery drop and retry totals. |
| `netmetric.push.queue.depth`, `netmetric.push.queue.oldest.age`, `netmetric.push.last.success` | Gauge | snapshots / seconds / Unix seconds | Core push-delivery queue and most recent successful send diagnostics. |
| `{prefix}_requests_in_flight`, `{prefix}_last_scrape_size_bytes` | Gauge | requests / bytes | Prometheus ASP.NET Core exporter in-flight and last payload size. |
| `{prefix}_scrapes_total`, `{prefix}_rate_limited_total`, `{prefix}_errors_total` | Counter | scrapes / events | Prometheus exporter totals; errors use a `reason` tag. |
| `{prefix}_scrape_duration_seconds` | Histogram | seconds | Successful scrape duration; exposition adds `_bucket`, `_sum`, and `_count` samples. |

`NetMetric.AWS` and cloud exporters map NetMetric values to provider SDK metrics; they do not add
another built-in collector ID family. Exporter output names may differ from these canonical IDs.

Certificate identity and host tags can create many distinct series. Keep them as ordinary tags unless
the receiving backend has an explicit cardinality and privacy policy for promoting them to dimensions.

Exporter output names can differ from these canonical IDs. For example, the Prometheus exporter
normalizes punctuation and applies its reserved-name and suffix rules; see the
[Prometheus integration notes in the README](../../README.md#prometheus-integration).
