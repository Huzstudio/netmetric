# Exporters and configuration

## Prometheus pull

Register `AddNetMetricPrometheusScraping` and use `MapNetMetricPrometheus` to map the scrape endpoint in ASP.NET Core. The [ASP.NET Core sample](../examples/NetMetric.Examples.AspNetCore/) enables `ExportOnScrape` so the same collection cycle can also forward the batch. Configure Prometheus to scrape the application address and metrics path.

Choose the endpoint exposure and access controls appropriate to your deployment. The example binds to loopback.

## OTLP push

Register `AddNetMetricOtlpExporter` from `NetMetric.OpenTelemetryBridge.DependencyInjection`. Configure `Endpoint` with the receiver’s OTLP/HTTP metrics URL and set `Resource` to identify the service. The example receiver uses `http://127.0.0.1:14318/v1/metrics`. A Console host can call `CollectAndExportAllAsync` once. A Worker can schedule collection using a hosted service, as shown in the [Worker sample](../examples/NetMetric.Examples.Worker/).

## Other destinations

Select the corresponding package for Azure Monitor, CloudWatch, Elastic, EventCounters, InfluxDB, JSON Console, or Stackdriver. Review its options and registration methods in the [package source and XML API documentation](../src/). Supply endpoints and credentials through the application's normal configuration system.

When running multiple exporters, verify each destination independently. Keep metric dimensions bounded and review each exporter's delivery and timeout settings before selecting a collection interval.
