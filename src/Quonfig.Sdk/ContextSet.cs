using System;
using System.Collections;
using System.Collections.Generic;

namespace Quonfig.Sdk;

/// <summary>
/// Named-context bag for evaluation. A <see cref="ContextSet"/> holds one or more named contexts
/// (e.g. <c>"user"</c>, <c>"device"</c>) and supports dotted-property lookup (e.g.
/// <c>"user.email"</c>).
///
/// <para>The magic property names <c>prefab.current-time</c>, <c>quonfig.current-time</c>, and
/// <c>reforge.current-time</c> resolve to the current wall-clock time in milliseconds since the
/// epoch — mirrors sdk-java and sdk-go.</para>
/// </summary>
public sealed class ContextSet : IDictionary<string, ContextProperties>
{
    // A plain set owns _data. A layered view (built by Layer for one evaluation, qfg-hcu43.6) has
    // _data null and reads its two or three plain layers, lowest precedence first. A layered view
    // never reaches caller code; if any public member is used on one, it first builds _data as
    // the deep merge MergeContexts would have built.
    private Dictionary<string, ContextProperties>? _data;
    private readonly ContextSet? _l0;
    private readonly ContextSet? _l1;
    private readonly ContextSet? _l2;

    /// <summary>Initializes an empty context set.</summary>
    public ContextSet()
    {
        _data = new Dictionary<string, ContextProperties>(StringComparer.Ordinal);
    }

    private ContextSet(ContextSet l0, ContextSet l1, ContextSet? l2)
    {
        _l0 = l0;
        _l1 = l1;
        _l2 = l2;
    }

    // Read-only empty set for an evaluation with no context at all. Internal: nothing writes to it.
    internal static readonly ContextSet Empty = new();

    private bool IsLayered => _l0 is not null;

    private Dictionary<string, ContextProperties> Data => _data ?? Materialize();

    /// <summary>
    /// Layers <paramref name="upper"/> over <paramref name="lower"/> without copying either: a
    /// named context in <paramref name="upper"/> replaces the whole same-named context below it,
    /// and enumeration yields the same names, in the same order, with the same properties as the
    /// deep merge of the two (lower first, then upper). Returns a layer itself when only one is
    /// non-empty, and null when both are null or empty. More than three layers fall back to the
    /// deep merge.
    /// </summary>
    internal static ContextSet? Layer(ContextSet? lower, ContextSet? upper)
    {
        ContextSet? a = null, b = null, c = null, d = null;
        int n = 0;
        Collect(lower, ref a, ref b, ref c, ref d, ref n);
        Collect(upper, ref a, ref b, ref c, ref d, ref n);
        switch (n)
        {
            case 0:
                return null;
            case 1:
                return a;
            case 2:
                return new ContextSet(a!, b!, null);
            case 3:
                return new ContextSet(a!, b!, c);
            default:
                var merged = new ContextSet();
                CopyInto(merged.Data, a!);
                CopyInto(merged.Data, b!);
                CopyInto(merged.Data, c!);
                CopyInto(merged.Data, d!);
                return merged;
        }
    }

    private static void Collect(
        ContextSet? set, ref ContextSet? a, ref ContextSet? b, ref ContextSet? c, ref ContextSet? d, ref int n)
    {
        if (set is null) return;
        if (set.IsLayered)
        {
            Add(set._l0!, ref a, ref b, ref c, ref d, ref n);
            Add(set._l1!, ref a, ref b, ref c, ref d, ref n);
            if (set._l2 is not null) Add(set._l2, ref a, ref b, ref c, ref d, ref n);
            return;
        }
        if (set.Data.Count == 0) return;
        Add(set, ref a, ref b, ref c, ref d, ref n);
    }

    private static void Add(
        ContextSet layer, ref ContextSet? a, ref ContextSet? b, ref ContextSet? c, ref ContextSet? d, ref int n)
    {
        switch (n)
        {
            case 0: a = layer; break;
            case 1: b = layer; break;
            case 2: c = layer; break;
            case 3: d = layer; break;
            default:
                // Five or more layers: merge the top two now. Not reached by the client, which
                // layers at most three.
                var merged = new ContextSet();
                CopyInto(merged.Data, d!);
                CopyInto(merged.Data, layer);
                d = merged;
                return;
        }
        n++;
    }

    // The deep merge the client always did: each named context's properties copied into a fresh
    // ContextProperties, a later layer replacing an earlier same-named context in place.
    private static void CopyInto(Dictionary<string, ContextProperties> dest, ContextSet src)
    {
        foreach (var kv in src.EnumerateNamed())
        {
            var props = new ContextProperties();
            foreach (var p in kv.Value.Entries) props[p.Key] = p.Value;
            dest[kv.Key] = props;
        }
    }

    private Dictionary<string, ContextProperties> Materialize()
    {
        var built = new Dictionary<string, ContextProperties>(StringComparer.Ordinal);
        CopyInto(built, _l0!);
        CopyInto(built, _l1!);
        if (_l2 is not null) CopyInto(built, _l2);
        return System.Threading.Interlocked.CompareExchange(ref _data, built, null) ?? built;
    }

    /// <summary>Looks up a named context: the highest layer that has it, for a layered view.</summary>
    internal bool TryGetNamed(string name, out ContextProperties props)
    {
        if (!IsLayered || _data is not null)
        {
            return Data.TryGetValue(name, out props!);
        }
        if (_l2 is not null && _l2.Data.TryGetValue(name, out props!)) return true;
        if (_l1!.Data.TryGetValue(name, out props!)) return true;
        return _l0!.Data.TryGetValue(name, out props!);
    }

    /// <summary>
    /// Allocation-free enumeration of the named contexts, in the order the public enumerator (or,
    /// for a layered view, the deep merge) yields them.
    /// </summary>
    internal NamedEnumerable EnumerateNamed() => new(this);

    /// <summary>
    /// Looks up <paramref name="key"/> in the named context <paramref name="contextName"/>, the
    /// two halves of a dotted property name split once ahead of time. The caller handles the
    /// <c>*.current-time</c> names.
    /// </summary>
    internal ContextLookup LookupSplit(string contextName, string key)
    {
        if (!TryGetNamed(contextName, out var nc)) return ContextLookup.Absent;
        if (!nc.TryGetValue(key, out var v)) return ContextLookup.Absent;
        return ContextLookup.Present(v);
    }

    internal readonly struct NamedEnumerable
    {
        private readonly ContextSet _set;

        public NamedEnumerable(ContextSet set) => _set = set;

        public NamedEnumerator GetEnumerator() => new(_set);
    }

    internal struct NamedEnumerator
    {
        private readonly ContextSet? _a;
        private readonly ContextSet? _b;
        private readonly ContextSet? _c;
        private readonly int _count;
        private int _layer;
        private bool _started;
        private Dictionary<string, ContextProperties>.Enumerator _it;
        private KeyValuePair<string, ContextProperties> _current;

        public NamedEnumerator(ContextSet set)
        {
            if (set.IsLayered && set._data is null)
            {
                _a = set._l0;
                _b = set._l1;
                _c = set._l2;
                _count = set._l2 is null ? 2 : 3;
            }
            else
            {
                _a = set;
                _b = null;
                _c = null;
                _count = 1;
            }
            _layer = 0;
            _started = false;
            _it = default;
            _current = default;
        }

        public readonly KeyValuePair<string, ContextProperties> Current => _current;

        public bool MoveNext()
        {
            while (true)
            {
                if (!_started)
                {
                    if (_layer >= _count) return false;
                    _it = LayerAt(_layer)!.Data.GetEnumerator();
                    _started = true;
                }
                while (_it.MoveNext())
                {
                    var kv = _it.Current;
                    if (_count == 1)
                    {
                        _current = kv;
                        return true;
                    }
                    // A name already yielded by a lower layer was yielded with its top value.
                    bool below = false;
                    for (int j = 0; j < _layer; j++)
                    {
                        if (LayerAt(j)!.Data.ContainsKey(kv.Key))
                        {
                            below = true;
                            break;
                        }
                    }
                    if (below) continue;
                    var value = kv.Value;
                    for (int j = _count - 1; j > _layer; j--)
                    {
                        if (LayerAt(j)!.Data.TryGetValue(kv.Key, out var top))
                        {
                            value = top;
                            break;
                        }
                    }
                    _current = new KeyValuePair<string, ContextProperties>(kv.Key, value);
                    return true;
                }
                _layer++;
                _started = false;
            }
        }

        private readonly ContextSet? LayerAt(int i) => i switch
        {
            0 => _a,
            1 => _b,
            _ => _c,
        };
    }

    /// <summary>
    /// Looks up a property by name. A name with a dot (e.g. <c>"user.email"</c>) selects the
    /// named context before the dot; a bare name selects the unnamed (<c>""</c>) context, matching
    /// sdk-go's <c>splitAtFirstDot</c>. The magic <c>*.current-time</c> properties bypass the
    /// stored data.
    /// </summary>
    public ContextLookup GetContextValue(string? propertyName)
    {
        if (propertyName is null) return ContextLookup.Absent;

        if (propertyName == "prefab.current-time"
            || propertyName == "quonfig.current-time"
            || propertyName == "reforge.current-time")
        {
            return ContextLookup.Present(new ContextValueLong(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }

        string contextName;
        string key;
#if NETSTANDARD2_0
        int dot = propertyName.IndexOf('.');
#else
        int dot = propertyName.IndexOf('.', StringComparison.Ordinal);
#endif
        if (dot < 0)
        {
            contextName = "";
            key = propertyName;
        }
        else
        {
            contextName = propertyName.Substring(0, dot);
            key = propertyName.Substring(dot + 1);
        }

        return LookupSplit(contextName, key);
    }

    /// <inheritdoc/>
    public ContextProperties this[string key]
    {
        get => Data[key];
        set => Data[key] = value;
    }

    /// <inheritdoc/>
    public ICollection<string> Keys => Data.Keys;

    /// <inheritdoc/>
    public ICollection<ContextProperties> Values => Data.Values;

    /// <inheritdoc/>
    public int Count => Data.Count;

    /// <inheritdoc/>
    public bool IsReadOnly => false;

    /// <inheritdoc/>
    public void Add(string key, ContextProperties value) => Data.Add(key, value);

    /// <inheritdoc/>
    public void Add(KeyValuePair<string, ContextProperties> item) => Data.Add(item.Key, item.Value);

    /// <inheritdoc/>
    public void Clear() => Data.Clear();

    /// <inheritdoc/>
    public bool Contains(KeyValuePair<string, ContextProperties> item) =>
        Data.TryGetValue(item.Key, out var v) && Equals(v, item.Value);

    /// <inheritdoc/>
    public bool ContainsKey(string key) => Data.ContainsKey(key);

    /// <inheritdoc/>
    public void CopyTo(KeyValuePair<string, ContextProperties>[] array, int arrayIndex)
    {
        ((ICollection<KeyValuePair<string, ContextProperties>>)Data).CopyTo(array, arrayIndex);
    }

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, ContextProperties>> GetEnumerator() => Data.GetEnumerator();

    /// <inheritdoc/>
    public bool Remove(string key) => Data.Remove(key);

    /// <inheritdoc/>
    public bool Remove(KeyValuePair<string, ContextProperties> item) =>
        Contains(item) && Data.Remove(item.Key);

    /// <inheritdoc/>
    public bool TryGetValue(string key, out ContextProperties value)
    {
        if (Data.TryGetValue(key, out var v))
        {
            value = v;
            return true;
        }
        value = null!;
        return false;
    }

    IEnumerator IEnumerable.GetEnumerator() => Data.GetEnumerator();
}

/// <summary>
/// Properties of a single named context (e.g. all the fields under <c>"user"</c>). Each value
/// is a <see cref="ContextValue"/>; implicit conversions on <see cref="ContextValue"/> let
/// callers write <c>["plan"] = "pro"</c> instead of <c>new ContextValueString("pro")</c>.
/// </summary>
public sealed class ContextProperties : IDictionary<string, ContextValue>
{
    private readonly Dictionary<string, ContextValue> _data = new(StringComparer.Ordinal);

    // The backing dictionary, for allocation-free enumeration (struct enumerator) inside the SDK.
    // Same entries and order as the public enumerator. Internal code only reads it.
    internal Dictionary<string, ContextValue> Entries => _data;

    /// <inheritdoc/>
    public ContextValue this[string key]
    {
        get => _data[key];
        set => _data[key] = value;
    }

    /// <inheritdoc/>
    public ICollection<string> Keys => _data.Keys;

    /// <inheritdoc/>
    public ICollection<ContextValue> Values => _data.Values;

    /// <inheritdoc/>
    public int Count => _data.Count;

    /// <inheritdoc/>
    public bool IsReadOnly => false;

    /// <inheritdoc/>
    public void Add(string key, ContextValue value) => _data.Add(key, value);

    /// <inheritdoc/>
    public void Add(KeyValuePair<string, ContextValue> item) => _data.Add(item.Key, item.Value);

    /// <inheritdoc/>
    public void Clear() => _data.Clear();

    /// <inheritdoc/>
    public bool Contains(KeyValuePair<string, ContextValue> item) =>
        _data.TryGetValue(item.Key, out var v) && Equals(v, item.Value);

    /// <inheritdoc/>
    public bool ContainsKey(string key) => _data.ContainsKey(key);

    /// <inheritdoc/>
    public void CopyTo(KeyValuePair<string, ContextValue>[] array, int arrayIndex)
    {
        ((ICollection<KeyValuePair<string, ContextValue>>)_data).CopyTo(array, arrayIndex);
    }

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, ContextValue>> GetEnumerator() => _data.GetEnumerator();

    /// <inheritdoc/>
    public bool Remove(string key) => _data.Remove(key);

    /// <inheritdoc/>
    public bool Remove(KeyValuePair<string, ContextValue> item) =>
        Contains(item) && _data.Remove(item.Key);

    /// <inheritdoc/>
    public bool TryGetValue(string key, out ContextValue value)
    {
        if (_data.TryGetValue(key, out var v))
        {
            value = v;
            return true;
        }
        value = null!;
        return false;
    }

    IEnumerator IEnumerable.GetEnumerator() => _data.GetEnumerator();
}
