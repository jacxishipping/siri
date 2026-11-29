using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;

namespace JXAssistant.Windows.Screen;

internal sealed class CaptureDevice : IDisposable
{
    public IDirect3DDevice Device { get; }
    private CaptureDevice(IDirect3DDevice device) => Device = device;
    public void Dispose() => Device.Dispose();
    public static CaptureDevice Create()
    {
        nint native = 0, context = 0, dxgi = 0, inspectable = 0;
        try
        {
            var result = D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out native, out _, out context);
            if (result < 0)
            {
                if (context != 0) { Marshal.Release(context); context = 0; }
                if (native != 0) { Marshal.Release(native); native = 0; }
                Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 5, 0, 0x20, 0, 0, 7, out native, out _, out context));
            }
            var identifier = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, in identifier, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable));
            return new(WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable));
        }
        finally
        {
            if (inspectable != 0) Marshal.Release(inspectable);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (context != 0) Marshal.Release(context);
            if (native != 0) Marshal.Release(native);
        }
    }
    [DllImport("d3d11.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint featureLevels, uint featureLevelCount,
        uint sdkVersion, out nint device, out uint featureLevel, out nint immediateContext);
    [DllImport("d3d11.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
