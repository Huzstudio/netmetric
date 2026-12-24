# Verification and troubleshooting

## Start the local pipeline

From the repository root, start OpenTelemetry Collector Contrib and Prometheus in separate terminals.

```bash
otelcol-contrib --config=examples/otel-collector.yml
prometheus --config.file=examples/prometheus.yml --web.listen-address=127.0.0.1:19090
```

Start the [ASP.NET Core sample](../examples/NetMetric.Examples.AspNetCore/). Check `http://127.0.0.1:5080/metrics` for `netmetric_example_up`, then query the same metric in Prometheus at `http://127.0.0.1:19090`. Expect value `1`. The `job="aspnetcore"` series comes from the application scrape and `job="collector"` comes from the OTLP pipeline. Collector series carry a `service_name` label.

Use the [Grafana dashboard](../examples/grafana/netmetric-example-dashboard.json) with the Prometheus data source. The checked-in Prometheus configuration loads sample alert rules.

## Diagnose common failures

| Symptom | Check |
| --- | --- |
| Package restore fails | Confirm the SDK and the target frameworks shipped by the selected package version. From the repository, restore the solution in locked mode. |
| Scrape returns 404 | Verify the endpoint mapping, scrape path, server port, and application startup logs. |
| Scrape succeeds but the metric is missing | Check module registration, collector results, and platform-specific requirements. Verify collection has run. |
| OTLP delivery fails | Check the receiver is listening, the HTTP metrics path is correct, and `NETMETRIC_OTLP_ENDPOINT` is set in the application process. |
| Too many series | Inspect label values and replace unbounded dimensions with normalized values. |

Run `bash examples/smoke-test.sh` from the repository root after a Release solution build to check the example pipeline with local binaries.
