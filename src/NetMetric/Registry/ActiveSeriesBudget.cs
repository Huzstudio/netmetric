// <copyright file="ActiveSeriesBudget.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Registry;

/// <summary>
/// Limits active series across collection batches. Access is serialized by the collector.
/// </summary>
internal sealed class ActiveSeriesBudget(int limit, TimeSpan idleTimeout)
{
    private readonly Dictionary<string, LinkedListNode<ActiveSeries>> _byKey = new(StringComparer.Ordinal);
    private readonly LinkedList<ActiveSeries> _byLastUse = new();
    private DateTime _now;

    public int Count => _byKey.Count;

    public HashSet<string> Select(IEnumerable<string> keys, DateTime timestamp, CancellationToken ct)
    {
        // Keep idle time nondecreasing when the collection clock moves backwards.
        if (timestamp > _now)
            _now = timestamp;

        while (_byLastUse.First is { } first && _now - first.Value.LastUse >= idleTimeout)
        {
            _byKey.Remove(first.Value.Key);
            _byLastUse.RemoveFirst();
        }

        var available = limit - Count;
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys.Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (_byKey.ContainsKey(key))
                selected.Add(key);
            else if (available > 0)
            {
                selected.Add(key);
                available--;
            }
        }

        return selected;
    }

    public void Record(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (_byKey.TryGetValue(key, out var existing))
            {
                _byLastUse.Remove(existing);
                existing.Value = new ActiveSeries(key, _now);
                _byLastUse.AddLast(existing);
            }
            else
            {
                _byKey.Add(key, _byLastUse.AddLast(new ActiveSeries(key, _now)));
            }
        }
    }

    private readonly record struct ActiveSeries(string Key, DateTime LastUse);
}
