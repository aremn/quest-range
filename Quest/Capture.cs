using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using StereoKit;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace QuestRange;

// Capture just the game window. Share SK's device and copy the texture
// on its render thread before releasing each borrowed WGC frame.
sealed class Capture : IDisposable
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, in Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface(in Guid iid);
    }

    [DllImport("d3d11.dll")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
    delegate bool EnumWindow(nint hwnd, nint param);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindow callback, nint param);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(nint hwnd, StringBuilder text, int limit);
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetClientRect(nint wnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint wnd, ref Point point);
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int attr, out Rect rect, int size);

    public static nint GameWindow()
    {
        using var game = Process.GetProcessesByName("dota2").Single();
        var matches = new List<nint>();
        EnumWindows((wnd, _) =>
        {
            GetWindowThreadProcessId(wnd, out int id);
            if (id != game.Id || !IsWindowVisible(wnd)) return true;
            var title = new StringBuilder(512);
            GetWindowText(wnd, title, title.Capacity);
            if (title.ToString().StartsWith("Dota 2", StringComparison.OrdinalIgnoreCase)
                && !title.ToString().Contains("Tools", StringComparison.OrdinalIgnoreCase))
                matches.Add(wnd);
            return true;
        }, 0);
        if (matches.Count != 1) throw new IOException($"Expected one Dota 2 game window, found {matches.Count}.");
        return matches[0];
    }

    static IDirect3DDevice WrapDevice()
    {
        Guid iid = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c"); // IDXGIDevice
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(Backend.D3D11.D3DDevice, in iid, out var dxgi));
        try
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var device));
            try { return MarshalInterface<IDirect3DDevice>.FromAbi(device); }
            finally { Marshal.Release(device); }
        }
        finally { Marshal.Release(dxgi); }
    }

    static unsafe nint ImmediateContext()
    {
        var device = Backend.D3D11.D3DDevice;
        // ID3D11Device::GetImmediateContext (d3d11.h).
        var getContext = (delegate* unmanaged[Stdcall]<nint,nint*,void>)(*(nint**)device)[40];
        nint result = 0;
        getContext(device, &result);
        if (result == 0) throw new IOException("No D3D11 immediate context");
        return result;
    }

    readonly IDirect3DDevice device = WrapDevice();
    readonly nint context = ImmediateContext();
    readonly GraphicsCaptureItem item;
    readonly Direct3D11CaptureFramePool pool;
    readonly GraphicsCaptureSession session;
    readonly Stopwatch sinceFrame = Stopwatch.StartNew();
    readonly int left, top;
    readonly Windows.Graphics.SizeInt32 size;
    public readonly Tex Texture = new(TexType.ImageNomips, TexFormat.Bgra32);
    readonly Tex sample = new(TexType.ImageNomips, TexFormat.Bgra32);
    Color32[] rows, saved;
    Tex pending = new(TexType.ImageNomips, TexFormat.Bgra32);
    public Tex Left { get; private set; } = new(TexType.ImageNomips, TexFormat.Bgra32);
    public Tex Right { get; } = new(TexType.ImageNomips, TexFormat.Bgra32);
    public Stereo Stereo { get; } = new();
    public static long Now => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));
    public bool Ready { get; private set; }
    public Capture(nint window)
    {
        var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var ptr = factory.CreateForWindow(window, new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"));
        try { item = GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
        // WGC includes the non-client area. Panorama coordinates do not.
        size = item.Size;
        nint previous = SetThreadDpiAwarenessContext(-4); // Per-monitor aware v2
        try
        {
            var origin = new Point();
            Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(window, 9, out var bounds, Marshal.SizeOf<Rect>()));
            if (!GetClientRect(window, out var client) || !ClientToScreen(window, ref origin))
                throw new IOException("Could not locate the game viewport.");
            left = origin.X - bounds.Left;
            top = origin.Y - bounds.Top;
            if (left < 0 || top < 0 || left + client.Right > size.Width || top + client.Bottom > size.Height)
                throw new IOException("Game viewport exceeds the captured frame.");
            foreach (var tex in new[] { Texture, Left, Right, pending }) tex.SetSize(client.Right, client.Bottom);
            sample.SetSize(client.Right, Stereo.Rows);
            rows = new Color32[client.Right * Stereo.Rows];
            saved = new Color32[rows.Length];
        }
        finally { SetThreadDpiAwarenessContext(previous); }
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        session = pool.CreateCaptureSession(item);
        session.StartCapture();
    }

    public void Update(bool stereo = false)
    {
        if (!stereo) Stereo.Reset();
        // Both slots may be occupied if the desktop refreshes faster than OpenXR.
        for (int i = 0; i < 2; i++)
        {
            using var frame = pool.TryGetNextFrame();
            if (frame == null) break;
            ReadFrame(frame, stereo);
        }
        if (sinceFrame.Elapsed.TotalSeconds > 5)
            throw new IOException("Захват остановился. Разверни окно Dota 2, выбери его и перезапусти Quest Range.");
    }

    unsafe void ReadFrame(Direct3D11CaptureFrame frame, bool stereo)
    {
        if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
            throw new IOException("Window resized. Restart Quest Range after resizing Dota.");
        using var surface = frame.Surface;
        var texture = surface.As<IDirect3DDxgiInterfaceAccess>()
            .GetInterface(new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C"));
        try
        {
            // ID3D11DeviceContext::CopySubresourceRegion, slot 46 in d3d11.h.
            int* box = stackalloc int[] { left, top, 0, left + Texture.Width, top + Texture.Height, 1 };
            var copy = (delegate* unmanaged[Stdcall]<nint,nint,int,int,int,int,nint,int,int*,void>)(*(nint**)context)[46];
            if (!stereo) copy(context, Texture.GetNativeSurface(), 0, 0, 0, 0, texture, 0, box);
            else
            {
                for (int i = 0; i < Stereo.Rows; i++)
                {
                    box[1] = top + (i == 0 ? Texture.Height / 200 : i * Texture.Height / Stereo.Rows);
                    box[4] = box[1] + 1;
                    copy(context, sample.GetNativeSurface(), 0, 0, i, 0, texture, 0, box);
                }
                sample.GetColorData(ref rows);
                var tag = Stamp.Decode(rows.AsSpan(0, Texture.Width));
                long time = (long)frame.SystemRelativeTime.TotalMilliseconds;
                bool accepted = Stereo.Accept(tag, rows, time);
                if (accepted || tag is { Right: false })
                {
                    box[1] = top;
                    box[4] = top + Texture.Height;
                    copy(context, (accepted ? Right : pending).GetNativeSurface(), 0, 0, 0, 0, texture, 0, box);
                    if (accepted) (Left, pending) = (pending, Left);
                    else (rows, saved) = (saved, rows);
                }
            }
            sinceFrame.Restart();
            Ready = true;
        }
        finally { Marshal.Release(texture); }
    }

    public void Dispose()
    {
        session.Dispose();
        pool.Dispose();
        Marshal.Release(context);
        device.Dispose();
    }
}
