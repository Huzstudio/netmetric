// <copyright file="OtlpExportProtocol.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.OpenTelemetryBridge.Configurations;

/// <summary>
/// Selects the OTLP transport and encoding used to send metric snapshots.
/// </summary>
public enum OtlpExportProtocol
{
    /// <summary>HTTP POST with a Protobuf JSON body.</summary>
    HttpJson = 0,

    /// <summary>HTTP POST with a binary Protobuf body.</summary>
    HttpProtobuf = 1,

    /// <summary>Unary gRPC over HTTP/2 with binary Protobuf.</summary>
    Grpc = 2
}
