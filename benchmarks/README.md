# NetMetric benchmarks

The benchmark project compares focused metric update costs with active
`System.Diagnostics.Metrics` instruments. It reports elapsed time and allocated bytes; the
concurrent counter case uses 1, 8, and 32 writers.

Restore and build the solution, then run a selected benchmark from the repository root:

```sh
dotnet restore NetMetric.sln --locked-mode
dotnet build NetMetric.sln -c Release --no-restore
dotnet run --project benchmarks/NetMetric.Benchmarks -c Release -- --filter '*CounterUpdate*'
```

Run the full suite by omitting `--filter`. BenchmarkDotNet writes results under
`BenchmarkDotNet.Artifacts/`; those machine-specific reports are ignored by Git.

These cases measure instrument updates and a parallel counter workload. The .NET baseline uses a
`MeterListener` with a no-op callback so measurements are enabled. They do not include NetMetric
collection, OpenTelemetry SDK aggregation, exporter serialization, HTTP scrape, or backend I/O, so
the results are not an end-to-end exporter comparison. For useful comparisons, run Release builds
on an otherwise idle machine and record the runtime, operating system, CPU, and command with the
report. The parallel case includes `Parallel.For` scheduling overhead in both implementations; use
it to compare batched concurrent workloads rather than isolated update costs.
