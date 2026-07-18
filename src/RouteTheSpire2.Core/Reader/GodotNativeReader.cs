namespace RouteTheSpire2.Core.Reader;

/// <summary>
/// Clean-room native Godot reader: reads Control geometry and the scene-tree Node graph
/// straight from process memory using version-keyed struct offsets (from bind.manifest.json,
/// derived from Godot's MIT C++ source — NOT reverse-engineered from untapped-scry).
///
/// STATUS: the offset table for the shipped build is not yet calibrated (placeholders in
/// the manifest), so every accessor throws <see cref="ReaderNotCalibratedException"/> until
/// the offsets are filled and the differential harness (vs harness/golden) passes. The
/// mechanics below are complete; only the numbers are pending. See PROGRESS.md → Stage 1.
/// </summary>
internal sealed class GodotControl(ProcessMemory mem, ulong address, ControlOffsets off) : IGodotControl
{
    public (double X, double Y) Position
    {
        get
        {
            Require(off.PositionX, "control.positionX");
            Require(off.PositionY, "control.positionY");
            var x = mem.Read<float>(address + (ulong)off.PositionX!.Value);
            var y = mem.Read<float>(address + (ulong)off.PositionY!.Value);
            return (x, y);
        }
    }

    public (double Width, double Height) Size
    {
        get
        {
            Require(off.SizeX, "control.sizeX");
            Require(off.SizeY, "control.sizeY");
            var w = mem.Read<float>(address + (ulong)off.SizeX!.Value);
            var h = mem.Read<float>(address + (ulong)off.SizeY!.Value);
            return (w, h);
        }
    }

    public bool Visible
    {
        get
        {
            Require(off.Visible, "control.visible");
            return mem.Read<byte>(address + (ulong)off.Visible!.Value) != 0;
        }
    }

    private static void Require(int? value, string what)
    {
        if (value is null)
            throw new ReaderNotCalibratedException($"Godot offset '{what}' not calibrated for this build");
    }
}

/// <summary>Native scene-tree node. Same calibration status as <see cref="GodotControl"/>.</summary>
internal sealed class GodotNode(ProcessMemory mem, ClrConnection clr, ulong address, GodotOffsets off) : IGodotNode
{
    public ulong BaseAddress => address;

    public string Name
    {
        get
        {
            Require(off.Node.Name, "node.name");
            // Node name is a StringName/String pointer; concrete decode is calibrated with the offset.
            var namePtr = mem.ReadPointer(address + (ulong)off.Node.Name!.Value);
            return mem.ReadUtf8(namePtr);
        }
    }

    public IGodotNode? Parent
    {
        get
        {
            Require(off.Node.Parent, "node.parent");
            var p = mem.ReadPointer(address + (ulong)off.Node.Parent!.Value);
            return p == 0 ? null : new GodotNode(mem, clr, p, off);
        }
    }

    public IReadOnlyList<IGodotNode> Children
    {
        get
        {
            Require(off.Node.ChildrenPtr, "node.childrenPtr");
            Require(off.Node.ChildrenCount, "node.childrenCount");
            var arr = mem.ReadPointer(address + (ulong)off.Node.ChildrenPtr!.Value);
            var count = mem.Read<int>(address + (ulong)off.Node.ChildrenCount!.Value);
            var list = new List<IGodotNode>(Math.Clamp(count, 0, 512));
            for (var i = 0; i < count && i < 512; i++)
            {
                var childPtr = mem.ReadPointer(arr + (ulong)(i * 8));
                if (childPtr != 0) list.Add(new GodotNode(mem, clr, childPtr, off));
            }
            return list;
        }
    }

    public IDotNetObject? GetDotNetObject()
        // Native→managed bridge (port of getDotNetCoreObject). Resolved via the CoreCLR
        // binding once offsets are calibrated; see PROGRESS.md → Stage 1 open risk.
        => throw new ReaderNotCalibratedException("native→managed bridge not calibrated for this build");

    private static void Require(int? value, string what)
    {
        if (value is null)
            throw new ReaderNotCalibratedException($"Godot offset '{what}' not calibrated for this build");
    }
}
