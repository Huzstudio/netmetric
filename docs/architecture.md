# Architecture and metric instruments

## Instruments and metric identity

| Instrument | Use it for |
| --- | --- |
| Counter | A cumulative tally such as completed work items. |
| Gauge | A current value such as queue depth or process memory. |
| Timer | Elapsed time for a measured operation with a disposable scope. |
| Bucket histogram | A distribution aggregated into configured bucket boundaries. |
| Summary | Distribution quantiles computed in the instrument. |

Use a stable ID, descriptive name, and a consistent unit. Use bounded tags such as a normalized route or operation. Request identifiers, raw URLs, and user IDs make the number of series grow with traffic.

## Collection and delivery

1. Instrument your application or select a module that collects signals from the runtime or a service.
2. An `IModule` exposes its `IMetricCollector` implementations. A collector returns an `IMetric` or no sample.
3. `MetricManager` coordinates collection and export. A pull endpoint or a hosted service can trigger a collection cycle.
4. An exporter translates the collected metrics to the backend’s format.

## Package boundaries

Start with `NetMetric` for instruments and the registry, or `NetMetric.Abstractions` for contracts. Use `NetMetric.DependencyInjection` for service registration. Optional adapters, collectors, and exporters expose their own focused packages. A companion `DependencyInjection` package provides registration extensions where available.

For a custom module, implement the contracts in `NetMetric.Abstractions` and register the module in the service collection. The [shared sample registration](../examples/Common/ExampleMetrics.cs) demonstrates a collector that publishes a readiness gauge.
