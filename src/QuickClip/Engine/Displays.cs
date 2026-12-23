using System.Runtime.InteropServices;

namespace QuickClip.Engine;

public enum GpuVendor { Other, Nvidia, Amd, Intel }

public sealed record DisplayInfo(
    string DeviceName, int X, int Y, int Width, int Height, int RefreshRate, bool IsPrimary, bool IsRotated,
    nint Monitor, int AdapterIndex, int OutputIndex, GpuVendor Vendor, string AdapterName)
{
    public string Label => $"Screen {DeviceName.Replace(@"\\.\DISPLAY", "")} - {Width}x{Height} @ {RefreshRate} Hz{(IsPrimary ? " (main)" : "")}";
}

public static class Displays
{
    /// <summary>Every screen, with the graphics card it is plugged into (laptops often have two cards).</summary>
    public static (List<DisplayInfo> Displays, List<GpuVendor> Vendors) Query()
    {
        var displays = new List<DisplayInfo>();
        var vendors = new List<GpuVendor>();
        var iid = typeof(IDXGIFactory1).GUID;
        if (CreateDXGIFactory1(ref iid, out var factory) < 0) return (displays, vendors);

        for (uint a = 0; factory.EnumAdapters1(a, out var adapter) >= 0; a++)
        {
            adapter.GetDesc1(out var ad);
            var vendor = ad.VendorId switch
            {
                0x10DE => GpuVendor.Nvidia,
                0x1002 or 0x1022 => GpuVendor.Amd,
                0x8086 => GpuVendor.Intel,
                _ => GpuVendor.Other,
            };
            const uint softwareAdapter = 2;
            if ((ad.Flags & softwareAdapter) == 0 && !vendors.Contains(vendor)) vendors.Add(vendor);

            for (uint o = 0; adapter.EnumOutputs(o, out var output) >= 0; o++)
            {
                output.GetDesc(out var od);
                Marshal.ReleaseComObject(output);
                if (!od.AttachedToDesktop) continue;
                var r = od.DesktopCoordinates;
                var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                var hz = EnumDisplaySettings(od.DeviceName, -1, ref mode) && mode.dmDisplayFrequency > 1
                    ? (int)mode.dmDisplayFrequency : 60;
                displays.Add(new DisplayInfo(od.DeviceName, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, hz,
                    r is { Left: 0, Top: 0 }, od.Rotation > 1, od.Monitor, (int)a, (int)o, vendor, ad.Description));
            }
            Marshal.ReleaseComObject(adapter);
        }
        Marshal.ReleaseComObject(factory);
        return (displays, vendors);
    }

    public static DisplayInfo? Pick(List<DisplayInfo> displays, string wanted) =>
        displays.FirstOrDefault(d => d.DeviceName == wanted)
        ?? displays.FirstOrDefault(d => d.IsPrimary)
        ?? displays.FirstOrDefault();

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput output);
        void GetDesc(); void CheckInterfaceSupport();
        void GetDesc1(out DXGI_ADAPTER_DESC1 desc);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void GetDesc(out DXGI_OUTPUT_DESC desc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long Luid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public RECT DesktopCoordinates;
        [MarshalAs(UnmanagedType.Bool)] public bool AttachedToDesktop;
        public uint Rotation;
        public nint Monitor;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
}
