using System.Runtime.InteropServices;
using System.Text;

namespace RouteTheSpire2.Core.Reader;

/// <summary>
/// Thin RAII wrapper over an OpenProcess handle with typed ReadProcessMemory helpers.
/// The raw-memory foundation the clean-room Godot reader stands on.
/// </summary>
public sealed class ProcessMemory : IDisposable
{
    private nint _handle;

    public bool IsOpen => _handle != 0;

    public bool Open(int pid)
    {
        Dispose(); // a re-open must not leak the previous handle
        _handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_VM_READ | NativeMethods.PROCESS_QUERY_INFORMATION, false, (uint)pid);
        return _handle != 0;
    }

    public unsafe bool ReadRaw(ulong address, Span<byte> buffer)
    {
        if (_handle == 0) return false;
        fixed (byte* p = buffer)
        {
            return NativeMethods.ReadProcessMemory(_handle, (nuint)address, p, (nuint)buffer.Length, out var read)
                   && (int)read == buffer.Length;
        }
    }

    public unsafe T Read<T>(ulong address) where T : unmanaged
    {
        T value = default;
        var span = new Span<byte>(&value, sizeof(T));
        return ReadRaw(address, span) ? value : default;
    }

    public ulong ReadPointer(ulong address) => Read<ulong>(address);

    /// <summary>Read a null-terminated UTF-8 string (bounded), for native node names.</summary>
    public string ReadUtf8(ulong address, int maxLen = 256)
    {
        if (address == 0) return "";
        Span<byte> buf = stackalloc byte[maxLen];
        if (!ReadRaw(address, buf)) return "";
        var end = buf.IndexOf((byte)0);
        return Encoding.UTF8.GetString(buf[..(end < 0 ? maxLen : end)]);
    }

    public void Dispose()
    {
        if (_handle != 0) { NativeMethods.CloseHandle(_handle); _handle = 0; }
    }
}
