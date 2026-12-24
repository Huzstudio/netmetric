# Configure collection and tags

## Register the core in a hosted application

Add `NetMetric.DependencyInjection` and call `AddNetMetricCore` on the host's service collection. Register the additional modules and exporter needed for your application.

```csharp
using NetMetric.DependencyInjection;

builder.Services.AddNetMetricCore(options =>
{
    options.TagAllowList = ["http.route", "http.request.method"];
    options.SensitiveTagKeys = ["tenant"];
    options.MaxActiveSeries = 2_000;
    options.SeriesIdleTimeout = TimeSpan.FromMinutes(10);
});
```

This example allows two application tag keys and applies a shared series budget. If you add `tenant` to the allowlist, the sensitive-key rule replaces its value with `[REDACTED]`. Tag matching is case-sensitive.

## Collection controls

| Option | Default | Behavior |
| --- | --- | --- |
| `EnableParallelCollectors` | `true` | Allow multiple collectors in a module to run concurrently. |
| `CollectorParallelism` | CPU count | Limit collector concurrency within a module. |
| `CollectorTimeoutMs` | 750 | Bound the wait for an individual collector. A nonpositive value disables the timeout. |
| `SamplingRate` | 1.0 | Select the fraction of measurements collected, between 0.0 and 1.0. |
| `MaxTagKeyLength` / `MaxTagValueLength` | 64 / 256 | Limit tag key and value lengths. |
| `MaxTagsPerMetric` | 64 | Bound the number of tags for a metric. |
| `MaxActiveSeries` | Unset | Optionally cap the number of active source series across collection batches. |

Use the [MetricOptions reference](../src/NetMetric.Abstractions/Options/MetricOptions.cs) for the complete public option set. The configuration-section overload of `AddNetMetricCore` carries trimming and dynamic-code annotations. The typed options delegate is available when configuring trim or AOT builds.
