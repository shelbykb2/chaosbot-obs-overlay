using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Overlay.Audio;

/// <summary>
/// A native IMMNotificationClient that only notes when the default playback device changes.
/// Windows calls it, so the capture never has to ask.
/// </summary>
/// <remarks>
/// It replaces a check every 500 ms that asked the audio service for the default device and its id.
/// That is a cross-process call; it usually took 2 ms but sometimes 25, on a thread that is meant to
/// drain audio packets every 15 ms.
/// <para>
/// Native AOT, like the capture: a block of native memory laid out as a COM object (vtable pointer
/// first) with static unmanaged callbacks, so nothing is marshalled and nothing can be trimmed.
/// Windows calls it on its own thread; the object tracks a real atomic COM reference count so
/// native memory is only freed once both the owner and Windows have released their references.
/// </para>
/// </remarks>
internal sealed unsafe class DefaultDeviceWatch : IDisposable
{
    private const int EPointer = unchecked((int)0x80004003);
    private const int NoInterface = unchecked((int)0x80004002);
    private const int ERender = 0;
    private const int EConsole = 0;

    private static readonly Guid IidUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IidNotificationClient = new("7991EEC9-7E89-4D85-8390-6C703CEC60C0");
    private static readonly nint* Vtable = BuildVtable();

    [StructLayout(LayoutKind.Sequential)]
    private struct Native
    {
        public nint* Vtbl;
        public int RefCount;
        public int Changed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    private nint _native;

    public DefaultDeviceWatch()
    {
        var native = (Native*)NativeMemory.AllocZeroed((nuint)sizeof(Native));
        native->Vtbl = Vtable;
        native->RefCount = 1;
        _native = (nint)native;
    }

    /// <summary>The IMMNotificationClient pointer to register.</summary>
    public nint ComPointer => Volatile.Read(ref _native);

    /// <summary>True once the default playback device has changed since this was made.</summary>
    public bool Changed
    {
        get
        {
            var ptr = (Native*)Volatile.Read(ref _native);
            return ptr != null && Volatile.Read(ref ptr->Changed) != 0;
        }
    }

    public void Dispose()
    {
        var ptr = Interlocked.Exchange(ref _native, 0);
        if (ptr != 0)
        {
            ReleaseCore(ptr);
        }
    }

    private static nint* BuildVtable()
    {
        var v = (nint*)NativeMemory.Alloc(8, (nuint)sizeof(nint));
        v[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&QueryInterface;
        v[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRef;
        v[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release;
        v[3] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, uint, int>)&OnDeviceStateChanged;
        v[4] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, int>)&OnDeviceAddedOrRemoved;
        v[5] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, int>)&OnDeviceAddedOrRemoved;
        v[6] = (nint)(delegate* unmanaged[Stdcall]<nint, int, int, char*, int>)&OnDefaultDeviceChanged;
        v[7] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, PropertyKey, int>)&OnPropertyValueChanged;
        return v;
    }

    private static uint AddRefCore(nint self)
        => (uint)Interlocked.Increment(ref ((Native*)self)->RefCount);

    private static uint ReleaseCore(nint self)
    {
        var remaining = Interlocked.Decrement(ref ((Native*)self)->RefCount);
        if (remaining == 0)
        {
            NativeMemory.Free((void*)self);
        }

        return (uint)Math.Max(0, remaining);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(nint self, Guid* iid, nint* result)
    {
        if (result == null)
        {
            return EPointer;
        }

        if (iid == null)
        {
            *result = 0;
            return EPointer;
        }

        if (*iid == IidUnknown || *iid == IidNotificationClient)
        {
            AddRefCore(self);
            *result = self;
            return 0;
        }

        *result = 0;
        return NoInterface;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(nint self) => AddRefCore(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(nint self) => ReleaseCore(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDeviceStateChanged(nint self, char* id, uint state) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDeviceAddedOrRemoved(nint self, char* id) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDefaultDeviceChanged(nint self, int flow, int role, char* id)
    {
        // Only the device the capture follows: playback, console role. A null id means there is none
        // now (unplugged); the capture reopens and backs off until one returns.
        if (flow == ERender && role == EConsole)
        {
            Volatile.Write(ref ((Native*)self)->Changed, 1);
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnPropertyValueChanged(nint self, char* id, PropertyKey key) => 0;

    /// <summary>Calls one of the object's own vtable slots, the way Windows would. For tests.</summary>
    internal int CallDefaultDeviceChanged(int flow, int role)
        => ((delegate* unmanaged[Stdcall]<nint, int, int, char*, int>)Vtable[6])(ComPointer, flow, role, null);

    /// <summary>For tests: QueryInterface through the vtable.</summary>
    internal int CallQueryInterface(Guid iid, out nint result)
    {
        nint r;
        var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Vtable[0])(ComPointer, &iid, &r);
        result = r;
        return hr;
    }

    /// <summary>For tests: Release through the vtable.</summary>
    internal uint CallRelease(nint comPointer)
        => ((delegate* unmanaged[Stdcall]<nint, uint>)Vtable[2])(comPointer);
}
