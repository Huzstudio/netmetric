// <copyright file="StackdriverExporterTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using Google.Cloud.Monitoring.V3;
using Grpc.Core;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Export.Stackdriver.Exporters;
using NetMetric.Export.Stackdriver.Internals;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class StackdriverExporterTests
{
    [Fact]
    public async Task ExportAsyncRetriesUnavailableWriteAndKeepsTheBatch()
    {
        var invoker = new RecordingCallInvoker(failures: 1, failureStatus: StatusCode.Unavailable);
        var client = new MetricServiceClientBuilder { CallInvoker = invoker }.Build();
        var exporter = CreateExporter(client, maxAttempts: 1);

        await exporter.ExportAsync([new Sample("request_count", new GaugeValue(4))]);

        Assert.Equal(2, invoker.AttemptCount);
        Assert.Equal(2, invoker.Requests.Count);
        Assert.All(invoker.Requests, request => Assert.Single(request.TimeSeries));
        Assert.All(invoker.Requests, request => Assert.Equal("projects/test-project", request.Name));
    }

    [Fact]
    public async Task ExportAsyncDoesNotRetryPermanentGrpcFailure()
    {
        var invoker = new RecordingCallInvoker(failures: 1, failureStatus: StatusCode.InvalidArgument);
        var client = new MetricServiceClientBuilder { CallInvoker = invoker }.Build();
        var exporter = CreateExporter(client, maxAttempts: 3);

        var error = await Assert.ThrowsAsync<RpcException>(() =>
            exporter.ExportAsync([new Sample("request_count", new GaugeValue(4))]));

        Assert.Equal(StatusCode.InvalidArgument, error.StatusCode);
        Assert.Equal(1, invoker.AttemptCount);
    }

    private static StackdriverExporter CreateExporter(MetricServiceClient client, int maxAttempts) =>
        new(client, Options.Create(new StackdriverExporterOptions
        {
            ProjectId = "test-project",
            EnableCreateDescriptors = false,
            BatchSize = 1,
            Retry = new RetryOptions
            {
                MaxAttempts = maxAttempts,
                InitialBackoffMs = 0,
                MaxBackoffMs = 0,
                Jitter = 0
            }
        }));

    private sealed class Sample(string name, MetricValue value)
        : MetricBase(name, name, InstrumentKind.Gauge)
    {
        public override object GetValue() => value;
    }

    private sealed class RecordingCallInvoker(int failures, StatusCode failureStatus) : CallInvoker
    {
        private int _attemptCount;

        public int AttemptCount => Volatile.Read(ref _attemptCount);
        public ConcurrentQueue<CreateTimeSeriesRequest> Requests { get; } = new();

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request) => throw new NotSupportedException();

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request)
        {
            var attempt = Interlocked.Increment(ref _attemptCount);
            if (request is CreateTimeSeriesRequest createTimeSeriesRequest)
            {
                Requests.Enqueue(createTimeSeriesRequest);
            }

            var response = attempt <= failures
                ? Task.FromException<TResponse>(new RpcException(new Status(failureStatus, "test failure")))
                : Task.FromResult(default(TResponse)!);

            return new AsyncUnaryCall<TResponse>(
                response,
                Task.FromResult(new Metadata()),
                static () => new Status(StatusCode.OK, string.Empty),
                static () => new Metadata(),
                static () => { });
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options) => throw new NotSupportedException();

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request) => throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options) => throw new NotSupportedException();
    }
}
