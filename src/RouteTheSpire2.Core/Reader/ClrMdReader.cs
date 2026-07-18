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
        try
        {
            var child = obj.ReadObjectField(Field(field));
            return child.IsNull ? null : new ClrInstanceObject(child);
        }
        catch { return null; }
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
