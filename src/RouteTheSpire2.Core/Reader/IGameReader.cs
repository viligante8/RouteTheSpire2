using RouteTheSpire2.Core.Geometry;

namespace RouteTheSpire2.Core.Reader;

/// <summary>Result of <see cref="IGameReader.GetWindowInfo"/> — mirrors win32.getWindowInfo.</summary>
public readonly record struct WindowInfo(bool Exists, bool Active, Rect Rect);

/// <summary>
/// A managed (.NET/CoreCLR) game object, read via ClrMD. Typed accessors replace the
/// dynamic <c>obj.get(field)</c> used in overlay.mjs (numbers, strings, nested objects,
/// and the native pointer bridge). Reads are by field NAME — the property that makes the
/// reader resilient to game patches that move addresses but keep names.
/// </summary>
public interface IDotNetObject
{
    /// <summary>Fully-qualified runtime type name (e.g. MegaCrit.Sts2....NNormalMapPoint). Port of getClassName().</summary>
    string ClassName { get; }

    /// <summary>
    /// Heap address — a stable identity for this object for as long as the heap snapshot
    /// lives. Lets a caller key on WHICH object it read rather than on some field's value,
    /// which is how a heap-observed map graph identifies its nodes and matches them to the
    /// on-screen points built from the very same objects. 0 for a type handle.
    /// </summary>
    ulong Address { get; }

    /// <summary>Read a reference-typed field as another managed object, or null.</summary>
    IDotNetObject? GetObject(string field);

    /// <summary>
    /// Read a collection field — <c>T[]</c>, <c>List&lt;T&gt;</c>, <c>HashSet&lt;T&gt;</c> or the
    /// values of a <c>Dictionary</c>, of a REFERENCE element type — as its elements. Empty when
    /// the field is absent, null, or of an unsupported shape; never throws.
    ///
    /// This reaches into BCL collection internals (<c>_items</c>/<c>_size</c>,
    /// <c>_entries</c>/<c>_count</c>), which is the one place the reader depends on the .NET
    /// runtime's layout rather than the game's own field names — so it is the first thing to
    /// re-check after a runtime bump.
    /// </summary>
    IReadOnlyList<IDotNetObject> GetObjects(string field);

    /// <summary>Read a numeric field (int/long/float/double/enum) as a double, or null.</summary>
    double? GetNumber(string field);

    /// <summary>Read a string field, or null.</summary>
    string? GetString(string field);

    /// <summary>Read a bool field, or null.</summary>
    bool? GetBool(string field);

    /// <summary>Read the native pointer a Godot C# wrapper holds (e.g. the NativePtr field).</summary>
    ulong GetPointer(string field);
}

/// <summary>A native Godot scene-tree node (read from process memory at version-keyed offsets).</summary>
public interface IGodotNode
{
    ulong BaseAddress { get; }
    string Name { get; }
    IGodotNode? Parent { get; }
    IReadOnlyList<IGodotNode> Children { get; }

    /// <summary>The managed .NET wrapper bound to this native node, or null. Port of getDotNetCoreObject.</summary>
    IDotNetObject? GetDotNetObject();
}

/// <summary>A native Godot Control (offset/size/visibility). Position is the LOCAL offset (see sumToRoot).</summary>
public interface IGodotControl
{
    (double X, double Y) Position { get; }
    (double Width, double Height) Size { get; }
    bool Visible { get; }
}

/// <summary>
/// The swap boundary: everything overlay.mjs asks of the memory engine. The scry-backed
/// Node reader, the clean-room ClrMD+Godot reader, and any test double all implement this.
/// Gated against <c>harness/golden/</c> via the differential harness.
/// </summary>
public interface IGameReader : IDisposable
{
    /// <summary>True once attached to a live game process with usable engine handles.</summary>
    bool IsConnected { get; }

    /// <summary>Attach to the given process id. Returns false if the runtimes can't be resolved.</summary>
    bool Connect(int pid);

    /// <summary>Release the attach (the game closed). <see cref="Connect"/> may be called again.</summary>
    void Disconnect();

    WindowInfo GetWindowInfo(string cls, string title);
    IDotNetObject? GetClass(string name);
    IGodotNode? GetNode(ulong ptr);
    IGodotControl? GetControl(ulong addr);

    /// <summary>Live managed objects whose type name matches <paramref name="typeRegex"/> (heap scan).</summary>
    IEnumerable<IDotNetObject> EnumerateManaged(string typeRegex);

    /// <summary>Raw process-memory read (for the calibrated heap-based map discovery).</summary>
    bool TryReadMemory(ulong address, Span<byte> buffer);

    /// <summary>
    /// Drop cached managed heap data so the next read reflects current process state. Every
    /// <see cref="IDotNetObject"/> obtained earlier is dead afterwards: using one can fault inside
    /// the CLR's data access library, which takes this process down rather than throwing.
    /// </summary>
    void Flush();
}
