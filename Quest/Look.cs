using StereoKit;
using static System.FormattableString;

namespace QuestRange;

// First-person head look. The head turns the Dota camera, and the flat screen
// follows the angle that the captured frame most likely shows, so the world
// stays put while a new frame is on its way.
sealed class Look
{
    public const float Level = 8, Lowest = 0, Highest = 55, Distance = 1.8f, Width = 3.1f;
    // Command to Lua, server tick, Panorama camera, render, window capture.
    public const double Lag = .1, Interval = .025;
    readonly Queue<(double At, float Yaw, float Pitch)> sent = new();
    Vec3 anchor = Vec3.Forward, pivot;
    float yaw, pitch = Level, shownYaw, shownPitch = Level;
    double nextAt;

    public float Pitch => pitch;

    // Degrees to the left of the anchor, matching Dota's counter-clockwise yaw.
    public static float Yaw(Vec3 anchor, Vec3 forward)
    {
        var flat = new Vec3(forward.x, 0, forward.z);
        if (flat.Magnitude < 1e-4f) return 0;
        flat = flat.Normalized;
        return MathF.Atan2(Vec3.Cross(anchor, flat).y, Vec3.Dot(anchor, flat)) * 180 / MathF.PI;
    }

    // Dota camera pitch for a head direction. Looking down raises it.
    public static float CameraPitch(Vec3 forward) =>
        Math.Clamp(Level - MathF.Asin(Math.Clamp(forward.y, -1, 1)) * 180 / MathF.PI, Lowest, Highest);

    static float Delta(float a, float b) => (a - b + 540) % 360 - 180;

    public bool Reset(Pose head, float pitch = Level)
    {
        var flat = new Vec3(head.Forward.x, 0, head.Forward.z);
        if (flat.Magnitude < .1f) return false;
        anchor = flat.Normalized;
        pivot = head.position;
        sent.Clear();
        yaw = shownYaw = 0;
        this.pitch = shownPitch = pitch;
        nextAt = 0;
        return true;
    }

    // A look command when the head moved far enough, at most every Interval seconds.
    public string? Step(Vec3 forward, double now)
    {
        float y = Yaw(anchor, forward), p = CameraPitch(forward);
        if (now < nextAt || (Math.Abs(Delta(y, yaw)) < .35f && Math.Abs(p - pitch) < .35f)) return null;
        yaw = y;
        pitch = p;
        nextAt = now + Interval;
        sent.Enqueue((now, y, p));
        return Invariant($"look {y:F1} {p:F1}");
    }

    public Panel Follow(double now, float aspect)
    {
        while (sent.Count > 0 && sent.Peek().At <= now - Lag)
            (_, shownYaw, shownPitch) = sent.Dequeue();
        return Place(shownYaw, shownPitch, aspect);
    }

    public Panel Place(float yawDegrees, float pitchDegrees, float aspect)
    {
        float a = yawDegrees * MathF.PI / 180, t = (pitchDegrees - Level) * MathF.PI / 180;
        var flat = new Vec3(anchor.x * MathF.Cos(a) + anchor.z * MathF.Sin(a), 0,
            anchor.z * MathF.Cos(a) - anchor.x * MathF.Sin(a));
        var forward = flat * MathF.Cos(t) - Vec3.Up * MathF.Sin(t);
        var up = Vec3.Up * MathF.Cos(t) + flat * MathF.Sin(t);
        return new Panel(pivot + forward * Distance - up * .12f, Vec3.Cross(flat, Vec3.Up), up, forward,
            Width, Width / aspect);
    }
}

// A fast swing of a tracked point. Two fast frames in a row start a strike, so a
// single tracking jump does not. The point has to slow down before the next one.
sealed class Swing(float strike)
{
    public const float Blade = 3.2f, Fist = 2.4f, Rest = 1f;
    Vec3 last;
    bool has, armed = true;
    int fast;

    public float Speed { get; private set; }

    public void Reset()
    {
        has = false;
        armed = true;
        fast = 0;
        Speed = 0;
    }

    public bool Step(Vec3 point, float dt)
    {
        if (!has || dt <= 0)
        {
            last = point;
            has = true;
            return false;
        }
        Speed = Vec3.Distance(point, last) / dt;
        last = point;
        fast = Speed >= strike ? fast + 1 : 0;
        if (Speed < Rest) armed = true;
        if (!armed || fast < 2) return false;
        armed = false;
        return true;
    }
}
