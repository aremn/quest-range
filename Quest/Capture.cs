using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using StereoKit;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace QuestRange;

// A first-person frame and the camera it was rendered with.
sealed class Frame(Tex texture)
{
    public readonly Tex Texture = texture;
    public FramePose Pose;
    public long Time;
}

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
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    // Dota stops drawing while its window is covered or minimized and slows down without focus.
    // Bring it to the front, so the player never leaves the headset for Alt+Tab.
    public void Focus()
    {
        if (IsIconic(window)) ShowWindow(window, 9);
        var front = GetForegroundWindow();
        if (front == window) return;
        uint self = GetCurrentThreadId(), owner = GetWindowThreadProcessId(front, out _);
        AttachThreadInput(self, owner, true);
        SetForegroundWindow(window);
        AttachThreadInput(self, owner, false);
    }

    public bool Focused => GetForegroundWindow() == window;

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

    // Recent first-person frames stay where they were rendered. They fill the view
    // while the game camera catches up with a fast head turn.
    public const int History = 4;
    readonly IDirect3DDevice device = WrapDevice();
    readonly nint context = ImmediateContext();
    readonly GraphicsCaptureItem item;
    readonly Direct3D11CaptureFramePool pool;
    readonly GraphicsCaptureSession session;
    readonly Stopwatch sinceFrame = Stopwatch.StartNew();
    readonly int left, top;
    readonly Windows.Graphics.SizeInt32 size;
    readonly Tex sample = new(TexType.ImageNomips, TexFormat.Bgra32);
    readonly Frame[] frames = new Frame[History];
    Color32[] row;
    int newest = -1;
    public readonly Tex Texture = new(TexType.ImageNomips, TexFormat.Bgra32);
    public static long Now => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));
    public bool Ready { get; private set; }
    public int Posed { get; private set; }

    readonly nint window;

    public Capture(nint window)
    {
        this.window = window;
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
            Texture.SetSize(client.Right, client.Bottom);
            for (int i = 0; i < History; i++)
            {
                frames[i] = new Frame(new Tex(TexType.ImageNomips, TexFormat.Bgra32));
                frames[i].Texture.SetSize(client.Right, client.Bottom);
            }
            sample.SetSize(Math.Min(client.Right, client.Right * (FramePose.Cells + 1) / 100), 1);
            row = new Color32[sample.Width];
        }
        finally { SetThreadDpiAwarenessContext(previous); }
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        session = pool.CreateCaptureSession(item);
        session.StartCapture();
    }

    // Posed first-person frames, newest first.
    public IEnumerable<Frame> Frames()
    {
        for (int i = 0; i < Math.Min(Posed, History); i++)
            yield return frames[(newest - i + History) % History];
    }

    public void Update()
    {
        // Keep only the latest frame. Both slots may be full when the desktop refreshes faster than OpenXR.
        Direct3D11CaptureFrame? latest = null;
        while (pool.TryGetNextFrame() is { } frame)
        {
            latest?.Dispose();
            latest = frame;
        }
        if (latest != null) using (latest) ReadFrame(latest);
        if (sinceFrame.Elapsed.TotalSeconds > 5)
            throw new IOException("Захват остановился. Разверни окно Dota 2, выбери его и перезапусти Quest Range.");
    }

    unsafe void ReadFrame(Direct3D11CaptureFrame frame)
    {
        if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
            throw new IOException("Window resized. Restart Quest Range after resizing Dota.");
        using var surface = frame.Surface;
        var texture = surface.As<IDirect3DDxgiInterfaceAccess>()
            .GetInterface(new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C"));
        try
        {
            // ID3D11DeviceContext::CopySubresourceRegion, slot 46 in d3d11.h.
            var copy = (delegate* unmanaged[Stdcall]<nint,nint,int,int,int,int,nint,int,int*,void>)(*(nint**)context)[46];
            int stamp = top + Texture.Height / 200;
            int* box = stackalloc int[] { left, stamp, 0, left + sample.Width, stamp + 1, 1 };
            copy(context, sample.GetNativeSurface(), 0, 0, 0, 0, texture, 0, box);
            sample.GetColorData(ref row);
            var target = Texture;
            if (FramePose.Decode(row, Texture.Width) is FramePose pose
                && (newest < 0 || frames[newest].Pose.Seq != pose.Seq))
            {
                newest = (newest + 1) % History;
                frames[newest].Pose = pose;
                frames[newest].Time = Now;
                target = frames[newest].Texture;
                Posed++;
            }
            box[1] = top;
            box[3] = left + Texture.Width;
            box[4] = top + Texture.Height;
            copy(context, target.GetNativeSurface(), 0, 0, 0, 0, texture, 0, box);
            sinceFrame.Restart();
            Ready = true;
        }
        finally { Marshal.Release(texture); }
    }

    // Leaving first person drops the frames of the last visit.
    public void Forget()
    {
        Posed = 0;
        newest = -1;
    }

    public void Dispose()
    {
        session.Dispose();
        pool.Dispose();
        Marshal.Release(context);
        device.Dispose();
    }
}
