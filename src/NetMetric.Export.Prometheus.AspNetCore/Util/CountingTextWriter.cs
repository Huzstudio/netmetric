// <copyright file="CountingTextWriter.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Text;

namespace NetMetric.Export.Prometheus.AspNetCore.Util;

/// <summary>
/// Writes a scrape response asynchronously and counts the encoded bytes accepted by the writer.
/// </summary>
internal sealed class CountingTextWriter : TextWriter
{
    private readonly Stream _stream;
    private readonly int _bufferSize;
    private readonly bool _leaveOpen;
    private StreamWriter? _writer;

    /// <summary>
    /// Initializes a writer backed by the scrape response stream.
    /// </summary>
    /// <param name="stream">The underlying stream.</param>
    /// <param name="encoding">The encoding used for the response.</param>
    /// <param name="bufferSize">The size of the underlying writer buffer.</param>
    /// <param name="leaveOpen">Whether to leave the stream open after disposing the writer.</param>
    public CountingTextWriter(Stream stream, Encoding encoding, int bufferSize, bool leaveOpen)
    {
        _stream = stream;
        _bufferSize = bufferSize;
        _leaveOpen = leaveOpen;
        Encoding = encoding;
    }

    /// <inheritdoc/>
    public override Encoding Encoding { get; }

    /// <summary>
    /// Gets the encoded byte count of successfully accepted writes.
    /// </summary>
    public long TotalBytes { get; private set; }

    /// <inheritdoc/>
    public override async Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
    {
        // Validation failures must leave the HTTP response untouched.
        _writer ??= new StreamWriter(_stream, Encoding, _bufferSize, _leaveOpen);
        await _writer.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        TotalBytes += Encoding.GetByteCount(buffer.Span);
    }

    /// <inheritdoc/>
    public override Task FlushAsync(CancellationToken cancellationToken) => _writer?.FlushAsync(cancellationToken) ?? Task.CompletedTask;

    /// <inheritdoc/>
    public override ValueTask DisposeAsync() =>
        _writer?.DisposeAsync() ?? (_leaveOpen ? ValueTask.CompletedTask : _stream.DisposeAsync());
}
