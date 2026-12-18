using System.Runtime.InteropServices;
using StereoKit;

namespace QuestRange;

// The game world as its own OpenXR projection layer under StereoKit's hands and weapons.
// Every pair is submitted with the poses and field of view it was rendered with, so the runtime
// corrects the head movement since then. Used only with the isolated Dota copy that renders both eyes.
internal sealed unsafe class WorldLayer : IDisposable
{
    // openxr.h, x64 layouts.
    [StructLayout(LayoutKind.Sequential)] struct XrPose { public Quat Orientation; public Vec3 Position; }
    [StructLayout(LayoutKind.Sequential)] struct XrFov { public float Left, Right, Up, Down; }
    [StructLayout(LayoutKind.Sequential)] struct XrView { public int Type; public nint Next; public XrPose Pose; public XrFov Fov; }
    [StructLayout(LayoutKind.Sequential)] struct XrViewState { public int Type; public nint Next; public ulong Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct XrViewLocateInfo { public int Type; public nint Next; public int Configuration; public long DisplayTime; public ulong Space; }
    [StructLayout(LayoutKind.Sequential)]
    struct XrSwapchainCreateInfo
    {
        public int Type; public nint Next; public ulong CreateFlags, UsageFlags; public long Format;
        public uint SampleCount, Width, Height, FaceCount, ArraySize, MipCount;
    }
    [StructLayout(LayoutKind.Sequential)] struct XrSwapchainImage { public int Type; public nint Next, Texture; }
    [StructLayout(LayoutKind.Sequential)] struct XrImageInfo { public int Type; public nint Next; public long Timeout; }
    [StructLayout(LayoutKind.Sequential)]
    struct XrProjectionView
    {
        public int Type; public nint Next; public XrPose Pose; public XrFov Fov;
        public ulong Swapchain; public int X, Y, Width, Height; public uint ArrayIndex;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct XrProjectionLayer { public int Type; public nint Next; public ulong Flags, Space; public uint ViewCount; public nint Views; }
    // Checked against sizeof in openxr.h.
    internal static int[] Layout => [sizeof(XrView), sizeof(XrViewLocateInfo), sizeof(XrSwapchainCreateInfo),
        sizeof(XrImageInfo), sizeof(XrProjectionView), sizeof(XrProjectionLayer)];
    // The game's image is sRGB-encoded. DXGI_FORMAT_R8G8B8A8_UNORM_SRGB lets the compositor decode it.
    const long Srgb = 29;

    struct Rendered { public ulong FrameId; public XrPose Left, Right; public (float X, float Y) Need; }

    readonly NativePoseBridge bridge;
    readonly EyePairs pairs;
    readonly ulong session = Backend.OpenXR.Session;
    readonly nint context = Capture.ImmediateContext();
    readonly delegate* unmanaged[Stdcall]<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, int> locate;
    readonly delegate* unmanaged[Stdcall]<ulong, XrSwapchainCreateInfo*, ulong*, int> create;
    readonly delegate* unmanaged[Stdcall]<ulong, uint, uint*, XrSwapchainImage*, int> images;
    readonly delegate* unmanaged[Stdcall]<ulong, XrImageInfo*, uint*, int> acquire;
    readonly delegate* unmanaged[Stdcall]<ulong, XrImageInfo*, int> wait, release;
    readonly delegate* unmanaged[Stdcall]<ulong, int> destroy;
    // xrEndFrame reads the views after the frame callback returns.
    readonly XrProjectionView* views = (XrProjectionView*)NativeMemory.AllocZeroed(2, (nuint)sizeof(XrProjectionView));
    readonly Rendered[] history = new Rendered[64];
    nint[] targets = [];
    ulong swapchain, first, shown;
    int width, height;
    readonly DisplayClock clock = new();

    internal sealed class DisplayClock
    {
        const long Second = 1_000_000_000;
        long lastTime, previous, period = Second / 90;

        // A display timestamp can advance by several refreshes. Only a unique
        // Quest rate is evidence: 25 ms is both 2 ticks at 80 Hz and 3 at 120.
        static long MatchPeriod(long step)
        {
            if (step <= 0 || step > 70_000_000) return 0; // Up to five 72 Hz refreshes plus rounding.
            long match = 0;
            ReadOnlySpan<int> rates = [72, 80, 90, 120];
            foreach (int hz in rates)
            {
                long tick = Second / hz;
                long count = (step + tick / 2) / tick;
                if (count == 0 || Math.Abs(step - count * tick) > step / 100) continue;
                if (match != 0) return 0;
                match = tick;
            }
            return match;
        }

        public long Predict(long time)
        {
            long candidate = lastTime == 0 ? 0 : MatchPeriod(time - lastTime);
            if (candidate != 0 && candidate == previous) period = candidate;
            previous = candidate;
            lastTime = time;
            return time + 2 * period;
        }
    }

    double shownAt = Time.Total;

    public WorldLayer(NativePoseBridge bridge)
    {
        this.bridge = bridge;
        pairs = new EyePairs(bridge, Backend.D3D11.D3DDevice);
        locate = (delegate* unmanaged[Stdcall]<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, int>)Function("xrLocateViews");
        create = (delegate* unmanaged[Stdcall]<ulong, XrSwapchainCreateInfo*, ulong*, int>)Function("xrCreateSwapchain");
        images = (delegate* unmanaged[Stdcall]<ulong, uint, uint*, XrSwapchainImage*, int>)Function("xrEnumerateSwapchainImages");
        acquire = (delegate* unmanaged[Stdcall]<ulong, XrImageInfo*, uint*, int>)Function("xrAcquireSwapchainImage");
        wait = (delegate* unmanaged[Stdcall]<ulong, XrImageInfo*, int>)Function("xrWaitSwapchainImage");
        release = (delegate* unmanaged[Stdcall]<ulong, XrImageInfo*, int>)Function("xrReleaseSwapchainImage");
        destroy = (delegate* unmanaged[Stdcall]<ulong, int>)Function("xrDestroySwapchain");
    }

    static nint Function(string name)
    {
        nint pointer = Backend.OpenXR.GetFunctionPtr(name);
        return pointer != 0 ? pointer : throw new IOException($"OpenXR runtime has no {name}.");
    }

    static void Check(int result, string call)
    {
        if (result < 0) throw new IOException($"{call} failed: XrResult {result}.");
    }

    // Stop submitting a frozen world and let Stage suspend input.
    public bool Stalled => Time.Total - shownAt > 1.5;

    // First person starts: drop the pairs of the last visit.
    public void Enter()
    {
        first = 0;
        shown = 0;
        shownAt = Time.Total;
    }

    // One symmetric frustum that covers both eyes of the headset. Tangents of the half width and half height.
    internal static (float X, float Y) Cover(ReadOnlySpan<(float Left, float Right, float Up, float Down)> eyes)
    {
        float x = 0, y = 0;
        foreach (var eye in eyes)
        {
            x = Math.Max(x, Math.Max(MathF.Tan(Math.Abs(eye.Left)), MathF.Tan(Math.Abs(eye.Right))));
            y = Math.Max(y, Math.Max(MathF.Tan(Math.Abs(eye.Up)), MathF.Tan(Math.Abs(eye.Down))));
        }
        return (x, y);
    }

    // What the game rendered for it: the window shape decides the vertical field of view. See EyeView in the DLL.
    internal static (float X, float Y) Fit((float X, float Y) need, int width, int height)
    {
        float x = Math.Max(need.X, need.Y * width / height);
        return (x, x * height / width);
    }

    // Sends both eye poses for the frame after next. That is when the pair the game starts now gets displayed:
    // Time still holds the display time of the previous frame while the app draws the next one.
    public void Publish(Look look)
    {
        var info = new XrViewLocateInfo { Type = 6, Configuration = 2, DisplayTime = clock.Predict(Backend.OpenXR.Time), Space = Backend.OpenXR.Space };
        var state = new XrViewState { Type = 11 };
        var eyes = stackalloc XrView[2];
        eyes[0] = eyes[1] = new XrView { Type = 7 };
        uint count = 0;
        Check(locate(session, &info, &state, 2, &count, eyes), "xrLocateViews");
        if (count != 2 || (state.Flags & 3) != 3) return; // Orientation and position are valid.
        var need = Cover([(eyes[0].Fov.Left, eyes[0].Fov.Right, eyes[0].Fov.Up, eyes[0].Fov.Down),
            (eyes[1].Fov.Left, eyes[1].Fov.Right, eyes[1].Fov.Up, eyes[1].Fov.Down)]);
        var left = ToPose(eyes[0].Pose);
        var right = ToPose(eyes[1].Pose);
        ulong id = bridge.Publish(look.Camera(left), look.Camera(right), need.X, need.Y);
        if (first == 0)
        {
            first = id;
            var separation = (right.position - left.position) * 1000;
            Console.WriteLine(FormattableString.Invariant($"OpenXR IPD {separation.Magnitude:F2} mm, rightward {Vec3.Dot(separation, left.Right):F2} mm, vertical {Vec3.Dot(separation, left.Up):F2} mm"));
        }
        history[id % 64] = new Rendered
        {
            FrameId = id, Left = eyes[0].Pose, Right = eyes[1].Pose, Need = need
        };
    }

    static Pose ToPose(XrPose pose) => new(pose.Position, pose.Orientation);

    // Adds the newest pair to this frame. A late game repeats the last one. False before the first pair.
    public bool Submit()
    {
        if (first != 0 && pairs.TryTake(Math.Max(shown, first - 1), out nint texture, out ulong id)
            && history[id % 64] is { } rendered && rendered.FrameId == id)
        {
            if (pairs.Width != width || pairs.Height != height) CreateSwapchain();
            Copy(texture);
            var (x, y) = Fit(rendered.Need, width, height);
            var fov = new XrFov { Left = -MathF.Atan(x), Right = MathF.Atan(x), Up = MathF.Atan(y), Down = -MathF.Atan(y) };
            for (int i = 0; i < 2; i++)
                views[i] = new XrProjectionView
                {
                    Type = 48, Pose = i == 0 ? rendered.Left : rendered.Right, Fov = fov,
                    Swapchain = swapchain, Width = width, Height = height, ArrayIndex = (uint)i
                };
            shown = id;
            shownAt = Time.Total;
        }
        if (shown == 0 || Stalled) return false;
        Backend.OpenXR.AddCompositionLayer(new XrProjectionLayer
        {
            Type = 35, Space = Backend.OpenXR.Space, ViewCount = 2, Views = (nint)views
        }, -1);
        return true;
    }

    void CreateSwapchain()
    {
        if (swapchain != 0)
        {
            Check(destroy(swapchain), "xrDestroySwapchain");
            swapchain = 0;
        }
        (width, height) = (pairs.Width, pairs.Height);
        var info = new XrSwapchainCreateInfo
        {
            Type = 9, UsageFlags = 0x31, // Color attachment, transfer destination, sampled.
            Format = Srgb, SampleCount = 1, Width = (uint)width, Height = (uint)height, FaceCount = 1, ArraySize = 2, MipCount = 1
        };
        ulong created = 0;
        Check(create(session, &info, &created), "xrCreateSwapchain");
        swapchain = created;
        uint count = 0;
        Check(images(swapchain, 0, &count, null), "xrEnumerateSwapchainImages");
        var found = new XrSwapchainImage[count];
        Array.Fill(found, new XrSwapchainImage { Type = 1000027001 });
        fixed (XrSwapchainImage* start = found) Check(images(swapchain, count, &count, start), "xrEnumerateSwapchainImages");
        targets = found.Select(i => i.Texture).ToArray();
        Console.WriteLine($"Стерео {width}x{height} на глаз.");
    }

    internal static void CheckWait(int result)
    {
        // XR_TIMEOUT_EXPIRED is positive. The image is still unavailable.
        if (result == 1) throw new TimeoutException("xrWaitSwapchainImage timed out after 1 s.");
        Check(result, "xrWaitSwapchainImage");
    }

    void Copy(nint texture)
    {
        var info = new XrImageInfo { Type = 55 };
        uint index = 0;
        Check(acquire(swapchain, &info, &index), "xrAcquireSwapchainImage");
        info = new XrImageInfo { Type = 56, Timeout = 1_000_000_000 };
        CheckWait(wait(swapchain, &info));
        // ID3D11DeviceContext::CopySubresourceRegion (46).
        var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, int*, void>)(*(nint**)context)[46];
        for (uint eye = 0; eye < 2; eye++) copy(context, targets[index], eye, 0, 0, 0, texture, eye, null);
        info = new XrImageInfo { Type = 57 };
        Check(release(swapchain, &info), "xrReleaseSwapchainImage");
    }

    public void Dispose()
    {
        if (swapchain != 0) destroy(swapchain);
        pairs.Dispose();
        Marshal.Release(context);
        NativeMemory.Free(views);
    }
}
