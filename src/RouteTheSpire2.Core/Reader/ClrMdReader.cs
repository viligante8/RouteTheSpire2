using Microsoft.Diagnostics.Runtime;

namespace RouteTheSpire2.Core.Reader;

/// <summary>
/// Holds the live ClrMD attach (DataTarget + ClrRuntime) to the game's CoreCLR and
/// resolves managed types/objects by NAME. This is the clean-room replacement for
/// HearthSim's DotNetCoreScry, built entirely on the MIT-licensed
/// Microsoft.Diagnostics.Runtime. Reading by name (not address) is what keeps the
/// reader resilient across game patches.
/// </summary>
public sealed class ClrConnection : IDisposable
{
    private DataTarget? _dataTarget;
    private ClrRuntime? _runtime;

    public bool IsAttached => _runtime is not null;

    public bool Attach(int pid)
    {
        try
        {
            Dispose(); // release any prior attach so re-connect never leaks a DataTarget
            _dataTarget = DataTarget.AttachToProcess(pid, suspend: false);
            var info = _dataTarget.ClrVersions.FirstOrDefault();
            if (info is null) { Dispose(); return false; }
            _runtime = info.CreateRuntime();
            return _runtime is not null;
        }
        catch
        {
            Dispose();
            return false;
        }
    }

    /// <summary>Drop cached heap data so the next read reflects current process state.</summary>
    public void Flush()
    {
        _typeCache.Clear(); // ClrType handles are invalidated by a flush
        _runtime?.FlushCachedData();
    }

    private readonly Dictionary<string, ClrType?> _typeCache = new();

    /// <summary>Resolve a type by fully-qualified name across all loaded modules (memoized).</summary>
    public ClrType? GetTypeByName(string name)
    {
        if (_runtime is null) return null;
        if (_typeCache.TryGetValue(name, out var cached)) return cached;
        ClrType? found = null;
        foreach (var module in _runtime.EnumerateModules())
        {
            found = module.GetTypeByName(name);
            if (found is not null) break;
        }
        _typeCache[name] = found;
        return found;
    }

    /// <summary>
    /// Enumerate live managed objects whose type name matches <paramref name="re"/>.
    /// Used to reach map-point wrappers directly off the heap (each carries its native
    /// pointer) without first walking the native scene tree — the entry point for
    /// calibrating the native Godot offsets against known golden geometry.
    /// </summary>
    public IEnumerable<ClrObject> EnumerateByType(System.Text.RegularExpressions.Regex re)
    {
        if (_runtime is null) yield break;
        foreach (var obj in _runtime.Heap.EnumerateObjects())
        {
            var n = obj.Type?.Name;
            if (n is not null && re.IsMatch(n)) yield return obj;
        }
    }

    public ClrAppDomain? Domain => _runtime?.AppDomains.FirstOrDefault();

    public void Dispose()
    {
        _typeCache.Clear(); // these belong to the runtime going away; a later attach must not see them
        _runtime?.Dispose();
        _runtime = null;
        _dataTarget?.Dispose();
        _dataTarget = null;
    }
}

/// <summary>
/// A managed type handle (from <c>GetClass</c>). Its <see cref="GetObject"/> reads
/// STATIC fields (e.g. <c>NGame.Instance</c>); numeric/string/bool statics likewise.
/// </summary>
internal sealed class ClrTypeObject(ClrConnection conn, ClrType type) : IDotNetObject
{
    public string ClassName => type.Name ?? "";

    /// <summary>A type handle is not an instance, so it has no heap identity.</summary>
    public ulong Address => 0;

    // C# auto-properties (e.g. `public static NGame Instance { get; }`) are backed by a
    // compiler-generated field `<Name>k__BackingField`, so try that when the plain name
    // isn't a field. Same trick the by-name reads need throughout.
    private ClrStaticField? Static(string field)
        => type.GetStaticFieldByName(field) ?? type.GetStaticFieldByName($"<{field}>k__BackingField");

    public IDotNetObject? GetObject(string field)
    {
        var sf = Static(field);
        var dom = conn.Domain;
        if (sf is null || dom is null) return null;
        var obj = sf.ReadObject(dom);
        return obj.IsNull ? null : new ClrInstanceObject(obj);
    }

    public IReadOnlyList<IDotNetObject> GetObjects(string field)
    {
        var sf = Static(field);
        var dom = conn.Domain;
        if (sf is null || dom is null) return Array.Empty<IDotNetObject>();
        try { return ClrCollections.ReadObjects(sf.ReadObject(dom)); }
        catch { return Array.Empty<IDotNetObject>(); }
    }

    public double? GetNumber(string field)
    {
        var sf = Static(field);
        var dom = conn.Domain;
        if (sf is null || dom is null) return null;
        return ClrRead.NumberFromStatic(sf, dom);
    }

    public string? GetString(string field)
    {
        var sf = Static(field);
        var dom = conn.Domain;
        return sf is null || dom is null ? null : sf.ReadString(dom);
    }

    public bool? GetBool(string field)
    {
        var sf = Static(field);
        var dom = conn.Domain;
        if (sf is null || dom is null) return null;
        return sf.Read<bool>(dom);
    }

    public ulong GetPointer(string field)
    {
        var sf = Static(field);
        var dom = conn.Domain;
        return sf is null || dom is null ? 0 : sf.ReadObject(dom).Address;
    }
}

/// <summary>A managed object instance; field accessors read INSTANCE fields by name.</summary>
internal sealed class ClrInstanceObject(ClrObject obj) : IDotNetObject
{
    public ClrObject Object => obj;
    public string ClassName => obj.Type?.Name ?? "";
    public ulong Address => obj.Address;

    // Resolve an auto-property to its backing field when the plain name isn't a field.
    private string Field(string field)
    {
        var t = obj.Type;
        if (t is null) return field;
        if (t.GetFieldByName(field) is not null) return field;
        var backing = $"<{field}>k__BackingField";
        return t.GetFieldByName(backing) is not null ? backing : field;
    }

    public IDotNetObject? GetObject(string field)
    {
        var f = Field(field);
        try
        {
            // Embedded value types (MapPoint.coord is a MapCoord struct) are read the same way by
            // callers; only the underlying access differs. Decide by field kind instead of trying
            // one and catching: a thrown exception per struct read dominated the map scan.
            if (obj.Type?.GetFieldByName(f) is not { } info) return null;
            if (info.IsObjectReference)
            {
                var child = obj.ReadObjectField(f);
                return child.IsNull ? null : new ClrInstanceObject(child);
            }
            var vt = obj.ReadValueTypeField(f);
            return vt.Type is null ? null : new ClrValueTypeObject(vt);
        }
        catch { return null; }
    }

    public IReadOnlyList<IDotNetObject> GetObjects(string field)
    {
        try
        {
            var coll = obj.ReadObjectField(Field(field));
            return coll.IsNull ? Array.Empty<IDotNetObject>() : ClrCollections.ReadObjects(coll);
        }
        catch { return Array.Empty<IDotNetObject>(); }
    }

    public double? GetNumber(string field)
    {
        try { return ClrRead.NumberFromInstance(obj, Field(field)); }
        catch { return null; }
    }

    public string? GetString(string field)
    {
        try { return obj.ReadStringField(Field(field)); }
        catch { return null; }
    }

    public bool? GetBool(string field)
    {
        try { return obj.ReadField<bool>(Field(field)); }
        catch { return null; }
    }

    public ulong GetPointer(string field)
    {
        // A Godot C# wrapper stores its native pointer as an integer (nint) field.
        var f = Field(field);
        try { return obj.ReadField<ulong>(f); }
        catch
        {
            try { return (ulong)obj.ReadField<long>(f); } catch { return 0; }
        }
    }
}

/// <summary>
/// An embedded value type (e.g. <c>MapCoord</c>). Presented as an ordinary object so callers
/// read <c>coord.col</c> the same way they read any other field; structs have no heap identity
/// of their own, so <see cref="Address"/> is the containing storage's address.
/// </summary>
internal sealed class ClrValueTypeObject(ClrValueType value) : IDotNetObject
{
    public string ClassName => value.Type?.Name ?? "";
    public ulong Address => value.Address;

    public IDotNetObject? GetObject(string field)
    {
        try
        {
            var child = value.ReadObjectField(field);
            if (!child.IsNull) return new ClrInstanceObject(child);
        }
        catch { /* fall through to a nested struct */ }
        try
        {
            var vt = value.ReadValueTypeField(field);
            return vt.Type is null ? null : new ClrValueTypeObject(vt);
        }
        catch { return null; }
    }

    public IReadOnlyList<IDotNetObject> GetObjects(string field)
    {
        try { return ClrCollections.ReadObjects(value.ReadObjectField(field)); }
        catch { return Array.Empty<IDotNetObject>(); }
    }

    public double? GetNumber(string field)
    {
        var f = value.Type?.GetFieldByName(field);
        if (f is null) return null;
        try
        {
            return f.ElementType switch
            {
                ClrElementType.Int32 => value.ReadField<int>(field),
                ClrElementType.UInt32 => value.ReadField<uint>(field),
                ClrElementType.Int64 => value.ReadField<long>(field),
                ClrElementType.UInt64 => value.ReadField<ulong>(field),
                ClrElementType.Int16 => value.ReadField<short>(field),
                ClrElementType.UInt16 => value.ReadField<ushort>(field),
                ClrElementType.Int8 => value.ReadField<sbyte>(field),
                ClrElementType.UInt8 => value.ReadField<byte>(field),
                ClrElementType.Float => value.ReadField<float>(field),
                ClrElementType.Double => value.ReadField<double>(field),
                _ => value.ReadField<int>(field), // enums
            };
        }
        catch { return null; }
    }

    public string? GetString(string field)
    {
        try { return value.ReadStringField(field); } catch { return null; }
    }

    public bool? GetBool(string field)
    {
        try { return value.ReadField<bool>(field); } catch { return null; }
    }

    public ulong GetPointer(string field)
    {
        try { return value.ReadField<ulong>(field); }
        catch
        {
            try { return (ulong)value.ReadField<long>(field); } catch { return 0; }
        }
    }
}

/// <summary>
/// Reads the elements of a managed collection.
///
/// Unlike the rest of the reader — which navigates by the GAME's field names and so survives
/// game patches — this depends on the .NET runtime's own collection layout:
/// <c>List&lt;T&gt;</c> stores <c>_items</c>/<c>_size</c> and <c>HashSet&lt;T&gt;</c> stores
/// <c>_entries</c>/<c>_count</c> with the element in <c>Entry.Value</c>; <c>Dictionary</c> has the
/// same shape with a lower-case <c>value</c>. Those have been stable for many releases, but a runtime bump is the thing that would break this, so it is kept in
/// ONE place and every failure degrades to an empty list rather than an exception.
/// </summary>
internal static class ClrCollections
{
    public static IReadOnlyList<IDotNetObject> ReadObjects(ClrObject coll)
    {
        var type = coll.Type;
        if (coll.IsNull || type is null) return Array.Empty<IDotNetObject>();

        if (type.IsArray) return FromArray(coll.AsArray(), null);

        // List<T> — contiguous backing array, only the first _size entries are live.
        if (type.GetFieldByName("_items") is not null)
        {
            var items = coll.ReadObjectField("_items");
            if (items.IsNull || items.Type?.IsArray != true) return Array.Empty<IDotNetObject>();
            return FromArray(items.AsArray(), (int?)ClrRead.NumberFromInstance(coll, "_size"));
        }

        // HashSet<T> / Dictionary<K,V> — Entry[] where each live slot holds the element in
        // Value / value. Freed slots have a null there for reference elements, so nulls are
        // simply skipped.
        if (type.GetFieldByName("_entries") is not null)
        {
            var entries = coll.ReadObjectField("_entries");
            if (entries.IsNull || entries.Type?.IsArray != true) return Array.Empty<IDotNetObject>();
            return FromEntries(entries.AsArray(), (int?)ClrRead.NumberFromInstance(coll, "_count"));
        }

        return Array.Empty<IDotNetObject>();
    }

    private static IReadOnlyList<IDotNetObject> FromArray(ClrArray array, int? liveCount)
    {
        var n = Clamp(liveCount, array.Length);
        var result = new List<IDotNetObject>(n);
        // A List<MapCoord> backs onto a MapCoord[], so struct elements are read in place.
        var structElements = array.Type?.ComponentType?.IsValueType == true;
        for (var i = 0; i < n; i++)
        {
            try
            {
                if (structElements)
                {
                    var v = array.GetStructValue(i);
                    if (v.Type is not null) result.Add(new ClrValueTypeObject(v));
                }
                else
                {
                    var e = array.GetObjectValue(i);
                    if (!e.IsNull) result.Add(new ClrInstanceObject(e));
                }
            }
            catch { /* skip unreadable slot */ }
        }
        return result;
    }

    private static IReadOnlyList<IDotNetObject> FromEntries(ClrArray entries, int? liveCount)
    {
        var n = Clamp(liveCount, entries.Length);
        var result = new List<IDotNetObject>(n);
        var field = entries.Type?.ComponentType?.GetFieldByName("value") is not null ? "value" : "Value";
        for (var i = 0; i < n; i++)
        {
            try
            {
                var e = entries.GetStructValue(i).ReadObjectField(field);
                if (!e.IsNull) result.Add(new ClrInstanceObject(e));
            }
            catch { /* skip unreadable slot */ }
        }
        return result;
    }

    // A corrupt/torn count must never index past the array.
    private static int Clamp(int? count, int length)
        => count is null or < 0 ? length : Math.Min(count.Value, length);
}

/// <summary>Numeric field coercion — reads whatever CLR primitive a field holds as a double.</summary>
internal static class ClrRead
{
    public static double? NumberFromInstance(ClrObject obj, string field)
    {
        var f = obj.Type?.GetFieldByName(field);
        if (f is null) return null;
        return f.ElementType switch
        {
            ClrElementType.Int32 => obj.ReadField<int>(field),
            ClrElementType.UInt32 => obj.ReadField<uint>(field),
            ClrElementType.Int64 => obj.ReadField<long>(field),
            ClrElementType.UInt64 => obj.ReadField<ulong>(field),
            ClrElementType.Int16 => obj.ReadField<short>(field),
            ClrElementType.UInt16 => obj.ReadField<ushort>(field),
            ClrElementType.Int8 => obj.ReadField<sbyte>(field),
            ClrElementType.UInt8 => obj.ReadField<byte>(field),
            ClrElementType.Float => obj.ReadField<float>(field),
            ClrElementType.Double => obj.ReadField<double>(field),
            _ => TryEnumOrNull(obj, field),
        };
    }

    private static double? TryEnumOrNull(ClrObject obj, string field)
    {
        try { return obj.ReadField<int>(field); } catch { return null; }
    }

    public static double? NumberFromStatic(ClrStaticField sf, ClrAppDomain dom)
    {
        return sf.ElementType switch
        {
            ClrElementType.Int32 => sf.Read<int>(dom),
            ClrElementType.UInt32 => sf.Read<uint>(dom),
            ClrElementType.Int64 => sf.Read<long>(dom),
            ClrElementType.Float => sf.Read<float>(dom),
            ClrElementType.Double => sf.Read<double>(dom),
            _ => null,
        };
    }
}
