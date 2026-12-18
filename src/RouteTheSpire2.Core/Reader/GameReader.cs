using RouteTheSpire2.Core.Geometry;

namespace RouteTheSpire2.Core.Reader;

/// <summary>
/// The clean-room <see cref="IGameReader"/>: composes the ClrMD managed reader
/// (<see cref="ClrConnection"/>), the native Godot reader (<see cref="GodotNode"/>/
/// <see cref="GodotControl"/>), and the Win32 window/memory primitives. No HearthSim
/// code or binaries involved — this is what makes the build legally distributable.
///
/// Managed reads (GetClass + object fields) work today; native Godot geometry reads
/// require the version-keyed offsets in bind.manifest.json to be calibrated (Stage 1).
/// </summary>
public sealed class GameReader(Bind bind) : IGameReader
{
    private readonly ClrConnection _clr = new();
    private readonly ProcessMemory _mem = new();
    private GodotOffsets _offsets = new();

    public bool IsConnected => _clr.IsAttached;

    public bool Connect(int pid)
    {
        _mem.Open(pid);
        _offsets = bind.OffsetsForCurrentVersion() ?? new GodotOffsets();
        return _clr.Attach(pid);
    }

    /// <summary>Drop cached managed heap data so the next frame reflects current state.</summary>
    public void Flush() => _clr.Flush();

    public WindowInfo GetWindowInfo(string cls, string title) => NativeMethods.GetWindowInfo(cls, title);

    public IDotNetObject? GetClass(string name)
    {
        var type = _clr.GetTypeByName(name);
        return type is null ? null : new ClrTypeObject(_clr, type);
    }

    public IGodotNode? GetNode(ulong ptr)
        => ptr == 0 ? null : new GodotNode(_mem, _clr, ptr, _offsets);

    public IGodotControl? GetControl(ulong addr)
        => addr == 0 ? null : new GodotControl(_mem, addr, _offsets.Control);

    /// <summary>Raw process memory (for offset calibration / diagnostics).</summary>
    public ProcessMemory Memory => _mem;

    public bool TryReadMemory(ulong address, Span<byte> buffer) => _mem.ReadRaw(address, buffer);

    /// <summary>Live managed objects whose type name matches <paramref name="regex"/> (heap scan).</summary>
    public IEnumerable<IDotNetObject> EnumerateManaged(string regex)
        => _clr.EnumerateByType(new System.Text.RegularExpressions.Regex(regex))
               .Select(o => (IDotNetObject)new ClrInstanceObject(o));

    public void Disconnect()
    {
        _clr.Dispose();
        _mem.Dispose();
    }

    public void Dispose() => Disconnect();
}
