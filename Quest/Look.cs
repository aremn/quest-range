using StereoKit;
using static System.FormattableString;

namespace QuestRange;

sealed class Look
{
    public const float Level = 8, Lowest = 0, Highest = 55, Distance = 1.8f, Width = 3.1f;
    public const double Interval = .025;
    Vec3 anchor = Vec3.Forward, pivot;
    float yaw, pitch = Level;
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
        yaw = 0;
        this.pitch = pitch;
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
        return Invariant($"look {y:F1} {p:F1}");
    }

    public Panel Map(float aspect) => new(
        pivot + anchor * Distance - Vec3.Up * .12f,
        Vec3.Cross(anchor, Vec3.Up), Vec3.Up, anchor, Width, Width / aspect);
}

// A fast swing of a tracked point. Two fast frames in a row start a strike, so a
// single tracking jump does not. Re-arm on rest or a reversal.
sealed class Swing(float strike)
{
    public const float Blade = 3.2f, Fist = 2.4f, Rest = 1f;
    Vec3 last, direction;
    bool has, armed = true;
    int fast;

    public float Speed { get; private set; }

    public void Reset()
    {
        has = false;
        armed = true;
        fast = 0;
        Speed = 0;
        direction = Vec3.Zero;
    }

    public bool Step(Vec3 point, float dt)
    {
        if (!has || dt <= 0)
        {
            last = point;
            has = true;
            return false;
        }
        var delta = point - last;
        Speed = delta.Magnitude / dt;
        if (Speed >= strike && Vec3.Dot(delta, direction) < -.5f * delta.Magnitude)
        {
            armed = true;
            fast = 0;
        }
        if (Speed >= strike) direction = delta.Normalized;
        last = point;
        fast = Speed >= strike ? fast + 1 : 0;
        if (Speed < Rest) armed = true;
        if (!armed || fast < 2) return false;
        armed = false;
        return true;
    }
}
