using System.Runtime.InteropServices;
using StereoKit;

namespace QuestRange;

// Draws the game's stereo eye pairs inside StereoKit's single PrimaryStereo OpenXR layer,
// using per-eye angular reprojection from the pose each pair was rendered with.
// Keeping one projection layer avoids SteamVR's multi-layer asymmetric-FOV doubling on hands.
internal sealed unsafe class WorldLayer : IDisposable
{
    // openxr.h, x64 layouts.
    [StructLayout(LayoutKind.Sequential)] struct XrPose { public Quat Orientation; public Vec3 Position; }
    [StructLayout(LayoutKind.Sequential)] struct XrFov { public float Left, Right, Up, Down; }
    [StructLayout(LayoutKind.Sequential)] struct XrView { public int Type; public nint Next; public XrPose Pose; public XrFov Fov; }
    [StructLayout(LayoutKind.Sequential)] struct XrViewState { public int Type; public nint Next; public ulong Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct XrViewLocateInfo { public int Type; public nint Next; public int Configuration; public long DisplayTime; public ulong Space; }

    // Checked against sizeof in openxr.h.
    internal static int[] Layout => [sizeof(XrView), sizeof(XrViewLocateInfo)];

    struct Rendered { public ulong FrameId; public XrPose Left, Right; public (float X, float Y) Need; }

    readonly NativePoseBridge bridge;
    readonly EyePairs pairs;
    readonly ulong session = Backend.OpenXR.Session;
    readonly nint context = Capture.ImmediateContext();
    readonly delegate* unmanaged[Stdcall]<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, int> locate;
    readonly Rendered[] history = new Rendered[64];
    readonly MaterialWorldEye material = CreateMaterial();
    Tex? leftEye, rightEye;
    Rendered current;
    ulong first, shown;
    int width, height;
    readonly DisplayClock clock = new();

    internal static MaterialWorldEye CreateMaterial()
    {
        var m = new MaterialWorldEye
        {
            FaceCull = Cull.None,
            DepthTest = DepthTest.LessOrEq,
            DepthWrite = false
        };
        return m;
    }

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

    static Vec4 Axis(Vec3 v) => new(v.x, v.y, v.z, 0);

    // Draws the newest pair into PrimaryStereo before hands and weapons. A late game repeats the last pair.
    public bool Submit(Look look, Pose head)
    {
        if (first != 0 && pairs.TryTake(Math.Max(shown, first - 1), out nint texture, out ulong id)
            && history[id % 64] is { } rendered && rendered.FrameId == id)
        {
            if (pairs.Width != width || pairs.Height != height || leftEye == null || rightEye == null)
                Resize(pairs.Width, pairs.Height);
            CopyPair(texture);
            current = rendered;
            shown = id;
            shownAt = Time.Total;
        }
        if (shown == 0 || Stalled || leftEye == null || rightEye == null) return false;
        var (x, y) = Fit(current.Need, width, height);
        ApplyMaterial(material, leftEye, rightEye, ToPose(current.Left), ToPose(current.Right), x, y, look, true);
        Renderer.SkyMaterial = material;
        Renderer.EnableSky = true;
        return true;
    }

    internal static void ApplyMaterial(MaterialWorldEye mat, Tex left, Tex right, Pose leftPose, Pose rightPose,
        float fitX, float fitY, Look look, bool skyEnabled)
    {
        mat.EyeLeft = left;
        mat.EyeRight = right;
        mat.LeftRight = Axis(leftPose.Right);
        mat.LeftUp = Axis(leftPose.Up);
        mat.LeftFwd = Axis(leftPose.Forward);
        mat.RightRight = Axis(rightPose.Right);
        mat.RightUp = Axis(rightPose.Up);
        mat.RightFwd = Axis(rightPose.Forward);
        mat.TanXy = new Vec4(fitX, fitY, skyEnabled ? 1f : 0f, 0.45f);
        mat.TexelSize = new Vec4(1f / Math.Max(1, left.Width), 1f / Math.Max(1, left.Height), left.Width, left.Height);
        var sun = look.DirFromDota(new Vec3(-35f, 55f, 75f)).Normalized;
        var east = look.DirFromDota(new Vec3(Look.UnitsPerMeter, 0, 0)).Normalized;
        var north = look.DirFromDota(new Vec3(0, Look.UnitsPerMeter, 0)).Normalized;
        mat.SunDir = Axis(sun);
        mat.SkyEast = Axis(east);
        mat.SkyNorth = Axis(north);
    }

    void Resize(int w, int h)
    {
        (width, height) = (w, h);
        leftEye = new Tex(TexType.ImageNomips, TexFormat.Rgba32) { AddressMode = TexAddress.Clamp };
        rightEye = new Tex(TexType.ImageNomips, TexFormat.Rgba32) { AddressMode = TexAddress.Clamp };
        leftEye.SetSize(width, height);
        rightEye.SetSize(width, height);
        Console.WriteLine($"Стерео {width}x{height} на глаз (single-layer).");
    }

    void CopyPair(nint texture)
    {
        // ID3D11DeviceContext::CopySubresourceRegion (46).
        // Shared texture is R8G8B8A8_UNORM (carrying sRGB bytes); StereoKit TexFormat.Rgba32 is R8G8B8A8_UNORM_SRGB (same family).
        var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, int*, void>)(*(nint**)context)[46];
        copy(context, leftEye!.GetNativeSurface(), 0, 0, 0, 0, texture, 0, null);
        copy(context, rightEye!.GetNativeSurface(), 0, 0, 0, 0, texture, 1, null);
    }

    public void Dispose()
    {
        pairs.Dispose();
        Marshal.Release(context);
    }
}
