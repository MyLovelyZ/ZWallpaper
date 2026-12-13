using System.Runtime.InteropServices;

namespace ZWallpaper.Desktop;

/// <summary>
/// Which GPU drives which monitor. On laptops with two GPUs (e.g. Intel + NVIDIA) the built-in
/// screen is wired to one and an external monitor often to the other. Rendering a wallpaper on
/// the GPU that drives its monitor avoids copying every frame between GPUs, and lets the other
/// GPU sleep (a big deal on battery).
/// </summary>
public static unsafe class GpuAdapters
{
    /// <summary>
    /// The DXGI description (e.g. "Intel(R) UHD Graphics") of the GPU driving
    /// <paramref name="displayDeviceName"/> (e.g. <c>\\.\DISPLAY1</c>), or null if unknown.
    /// </summary>
    public static string? AdapterFor(string displayDeviceName)
    {
        try
        {
            return Find(displayDeviceName);
        }
        catch
        {
            return null; // fall back to the system's default GPU
        }
    }

    private static string? Find(string displayDeviceName)
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        if (CreateDXGIFactory1(ref iid, out var factory) < 0)
            return null;
        try
        {
            for (uint a = 0; ; a++)
            {
                // IDXGIFactory1::EnumAdapters1 (vtable slot 12)
                if (Call<uint, IntPtr>(factory, 12, a, out var adapter) < 0)
                    return null; // DXGI_ERROR_NOT_FOUND: no more adapters
                try
                {
                    for (uint o = 0; ; o++)
                    {
                        // IDXGIAdapter::EnumOutputs (slot 7)
                        if (Call<uint, IntPtr>(adapter, 7, o, out var output) < 0)
                            break;
                        try
                        {
                            // IDXGIOutput::GetDesc (slot 7)
                            DXGI_OUTPUT_DESC od;
                            var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, DXGI_OUTPUT_DESC*, int>)Slot(output, 7);
                            if (getDesc(output, &od) < 0)
                                continue;
                            if (!string.Equals(new string(od.DeviceName), displayDeviceName, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        finally
                        {
                            Marshal.Release(output);
                        }

                        // IDXGIAdapter1::GetDesc1 (slot 10)
                        DXGI_ADAPTER_DESC1 ad;
                        var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC1*, int>)Slot(adapter, 10);
                        if (getDesc1(adapter, &ad) < 0)
                            return null;
                        var name = new string(ad.Description);
                        return string.IsNullOrWhiteSpace(name) ? null : name;
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    private static IntPtr Slot(IntPtr com, int index) => ((IntPtr*)*(IntPtr*)com)[index];

    private static int Call<TArg, TOut>(IntPtr com, int slot, TArg arg, out TOut result)
        where TArg : unmanaged where TOut : unmanaged
    {
        TOut r;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, TArg, TOut*, int>)Slot(com, slot);
        int hr = fn(com, arg, &r);
        result = r;
        return hr;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }
}
