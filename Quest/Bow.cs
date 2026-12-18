using StereoKit;

namespace QuestRange;

enum Phase { Empty, Arrow, Draw }

sealed class Bow
{
    public Phase Phase { get; private set; }
    public bool Primed => primed;
    bool held, primed;
    float grabbed;
    public void Reset() { Phase = Phase.Empty; held = false; primed = false; }

    public static string Shot(Vec3 start, Vec3 ray) =>
        FormattableString.Invariant($"shot {start.x:F2} {start.y:F2} {start.z:F2} {ray.x:F2} {ray.y:F2} {ray.z:F2}");

    public static bool AtString(Vec3 grip, Vec3 center, Vec3 hand) =>
        (center - hand).Magnitude <= .14f || (grip - hand).Magnitude <= .14f;

    public bool Step(float trigger, bool atShoulder, float separation, bool rapid, bool atString)
    {
        if (!held && trigger >= 0.7f)
        {
            held = true;
            if (atShoulder) Phase = Phase.Arrow;
        }
        if (held && trigger < 0.25f)
        {
            bool shot = Phase == Phase.Draw && primed && separation >= (rapid ? 0.19f : 0.34f);
            Reset();
            return shot;
        }
        if (held && atString && Phase != Phase.Draw)
        {
            Phase = Phase.Draw;
            grabbed = separation;
        }
        if (Phase == Phase.Draw && separation >= Math.Max(grabbed + .07f, rapid ? .22f : .40f)) primed = true;
        return false;
    }
}

// Forward points from the viewer into the screen. Up tilts with the first-person camera pitch.
record struct Panel(Vec3 Center, Vec3 Right, Vec3 Up, Vec3 Forward, float Width, float Height)
{
    public Vec2? Intersect(Vec3 origin, Vec3 ray)
    {
        float dot = Vec3.Dot(ray, Forward);
        if (dot <= 0.001f) return null;
        float distance = Vec3.Dot(Center - origin, Forward) / dot;
        if (distance <= 0) return null;
        Vec3 hit = origin + ray * distance - Center;
        float x = .5f + Vec3.Dot(hit, Right) / Width, y = .5f - Vec3.Dot(hit, Up) / Height;
        return x is >= 0 and <= 1 && y is >= 0 and <= 1 ? new Vec2(x, y) : null;
    }

    public Vec3 Point(Vec2 uv) => Center + Right * ((uv.x - .5f) * Width)
        + Up * ((.5f - uv.y) * Height) - Forward * .012f;

    public Quat Facing => Quat.LookAt(Vec3.Zero, -Forward, Up);
}
