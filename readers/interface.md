# Reader interface

The engine (`overlay.mjs`) reads game state through a small set of primitives. A
**reader** provides them. `createReader(pid, ctx)` returns `{ godot, dotnet, win32 }`
whose objects expose exactly the methods below — nothing else in `overlay.mjs`
knows which reader is active. This is the swap boundary for:

- **hearthsim** — passthrough over HearthSim's `untapped-scry` (current/default).
- future **own reader** — reimplementation (ClrMD for .NET, Godot source for offsets).

Select with env `OVERLAY_READER` (default `hearthsim`).

## Contract (every method a reader must supply)

Acquisition — `createReader(pid, { BIND, PATHS, log })` returns:

| Handle | Method | Returns |
|---|---|---|
| `dotnet` | `getClass(name)` | .NET static-class handle (or null) |
| `godot` | `getControl(addr)` | Control handle for a node base address |
| `godot` | `getNode(ptr)` | Godot node handle for a native pointer |
| `win32` | `getWindowInfo(class, title)` | `{ exists, active, rect:{x,y,width,height} }` |

.NET object handle (from `getClass(...)` or `.get(field)`):

| Method | Returns |
|---|---|
| `get(field)` | field value: number \| bool \| .NET-obj handle \| native ptr (number) |
| `getClassName()` | fully-qualified type name string |

Godot node handle (from `getNode`, `getChildren`, `getParent`):

| Method | Returns |
|---|---|
| `getBaseAddress()` | node base address (number) |
| `getParent()` | parent node handle |
| `getChildren()` | array of child node handles |
| `getName()` | node name string |
| `getDotNetCoreObject(dotnet)` | the node's .NET object handle (or null) |

Control handle (from `godot.getControl`):

| Method | Returns |
|---|---|
| `getPosition()` | `[x, y]` LOCAL offset (not global transform) |
| `getSize()` | `[w, h]` |
| `isVisible()` | bool |

That's the whole surface. A new reader is correct when the differential harness
(`harness/`) shows its primitive trace + `/positions` output match the golden
(captured from `hearthsim`) — discrete values exact, positions within epsilon.
