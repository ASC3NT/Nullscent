#nullable enable

using System;
using System.Collections.Generic;

namespace Nullscent.UI;

/// <summary>
/// Deterministic debounce scheduler for selection-driven media loads (backgrounds and audio previews).
/// Rapid selection changes supersede pending requests without triggering intermediate I/O or decode work.
/// </summary>
internal sealed class SelectionDebounce<T>
{
    private bool _hasPending;
    private T _pendingValue = default!;
    private double _remainingMs;
    private int _generation;

    public int Generation => _generation;
    public bool HasPending => _hasPending;

    public int Schedule(T value, double delayMs)
    {
        _generation++;
        _pendingValue = value;
        _remainingMs = Math.Max(0.0, delayMs);
        _hasPending = true;
        return _generation;
    }

    public int Cancel()
    {
        _generation++;
        _hasPending = false;
        _pendingValue = default!;
        _remainingMs = 0.0;
        return _generation;
    }

    public bool TryTakeDue(double elapsedMs, out T value, out int generation)
    {
        if (!_hasPending)
        {
            value = default!;
            generation = _generation;
            return false;
        }

        if (elapsedMs > 0.0)
            _remainingMs -= elapsedMs;

        if (_remainingMs <= 0.0)
        {
            _hasPending = false;
            value = _pendingValue;
            _pendingValue = default!;
            _remainingMs = 0.0;
            generation = _generation;
            return true;
        }

        value = default!;
        generation = _generation;
        return false;
    }
}

/// <summary>
/// Bounded LRU cache with deterministic eviction callback (used for Song Select background textures).
/// Supports caching null values (negative cache) so directories without background art avoid repeat disk scans.
/// </summary>
internal sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map;
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();
    private readonly Action<TValue>? _onEvict;

    public BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null, Action<TValue>? onEvict = null)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _map = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(capacity, comparer);
        _onEvict = onEvict;
    }

    public int Count => _map.Count;

    public bool TryGet(TKey key, out TValue value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            if (node != _order.First)
            {
                _order.Remove(node);
                _order.AddFirst(node);
            }
            value = node.Value.Value;
            return true;
        }

        value = default!;
        return false;
    }

    public void Put(TKey key, TValue value)
    {
        if (_map.TryGetValue(key, out var existing))
        {
            TValue oldValue = existing.Value.Value;
            existing.Value = (key, value);
            if (existing != _order.First)
            {
                _order.Remove(existing);
                _order.AddFirst(existing);
            }
            if (!EqualityComparer<TValue>.Default.Equals(oldValue, value))
                _onEvict?.Invoke(oldValue);
            return;
        }

        while (_map.Count >= _capacity && _order.Last is { } oldest)
        {
            _order.RemoveLast();
            _map.Remove(oldest.Value.Key);
            _onEvict?.Invoke(oldest.Value.Value);
        }

        var node = _order.AddFirst((key, value));
        _map[key] = node;
    }

    public void Clear()
    {
        if (_onEvict != null)
        {
            foreach (var entry in _order)
                _onEvict(entry.Value);
        }
        _order.Clear();
        _map.Clear();
    }
}
