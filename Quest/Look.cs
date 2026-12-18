using StereoKit;
using static System.FormattableString;

namespace QuestRange;

// Maps the headset to the first-person Dota camera. The anchor is the floor-plane direction
// of the head at the last recenter. Body is the Dota yaw that the anchor looks along
// (degrees, counter-clockwise, 0 looks north). Snap turns and recenters change Body.
sealed class Look
{
    public const float Level = 8, Lowest = 0, Highest = 55, Distance = 1.8f, Width = 3.1f;
    // Panorama places the first-person eye this high above the hero origin. It matches a 1.6 m eye.
    public const float Eye = 140, UnitsPerMeter = Eye / 1.6f;
    public const double Interval = 1.0 / 60;
    Vec3 anchor = Vec3.Forward, pivot;
    float sentYaw = float.NaN, sentPitch;
    double nextAt, refreshAt;

    public float Body { get; private set; }
    public Vec3 Anchor => anchor;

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

    public static float Delta(float a, float b) => ((a - b) % 360 + 540) % 360 - 180;
    static float Wrap(float yaw) => (yaw % 360 + 360) % 360;

    public bool Reset(Pose head)
    {
        var flat = new Vec3(head.Forward.x, 0, head.Forward.z);
        if (flat.Magnitude < .1f) return false;
        anchor = flat.Normalized;
        pivot = head.position;
        return true;
    }

    // First person starts where the hero faces.
    public bool Enter(Pose head, float body)
    {
        if (!Reset(head)) return false;
        Body = Wrap(body);
        sentYaw = float.NaN;
        nextAt = 0;
        return true;
    }

    // The anchor moves to the current gaze. The camera stays put.
    public void Recenter(Pose head)
    {
        float yaw = Yaw(anchor, head.Forward);
        if (Reset(head)) Body = Wrap(Body + yaw);
    }

    // Turn the body right (1) or left (-1). The world rotates around the player.
    public void Turn(int direction)
    {
        Body = Wrap(Body - 30 * direction);
        nextAt = 0;
    }

    public float CameraYaw(Vec3 forward) => Wrap(Body + Yaw(anchor, forward));

    // Refresh a stationary pose too, so a missed final look cannot leave the camera stuck.
    public string? Step(Vec3 forward, double now)
    {
        float y = CameraYaw(forward), p = CameraPitch(forward);
        // A still head repeats its command, so a lost one heals itself.
        if (now + 1e-6 < nextAt || (now < refreshAt && Math.Abs(Delta(y, sentYaw)) < .35f && Math.Abs(p - sentPitch) < .35f)) return null;
        sentYaw = y;
        sentPitch = p;
        // Keep the 60 Hz phase across 72/90 Hz XR ticks. Do not replay missed poses after a pause.
        nextAt = nextAt > 0 && now - nextAt < Interval ? nextAt + Interval : now + Interval;
        refreshAt = now + .25;
        return Invariant($"look {y:F1} {p:F1}");
    }

    // Headset direction of a Dota camera yaw and pitch (degrees down).
    public Vec3 Direction(float yaw, float pitch)
    {
        float r = Delta(yaw, Body) * MathF.PI / 180, t = pitch * MathF.PI / 180;
        var flat = new Vec3(anchor.x * MathF.Cos(r) + anchor.z * MathF.Sin(r), 0,
            -anchor.x * MathF.Sin(r) + anchor.z * MathF.Cos(r));
        return flat * MathF.Cos(t) - Vec3.Up * MathF.Sin(t);
    }

    // Dota yaw and pitch of a headset direction.
    public (float Yaw, float Pitch) Angles(Vec3 direction)
    {
        var dir = direction.Normalized;
        float yaw = Wrap(Body + MathF.Atan2(Vec3.Dot(dir, Vec3.Cross(Vec3.Up, anchor)), Vec3.Dot(dir, anchor)) * 180 / MathF.PI);
        return (yaw, -MathF.Asin(Math.Clamp(dir.y, -1, 1)) * 180 / MathF.PI);
    }

    // Dota world offset in units of a headset offset in meters.
    public Vec3 ToDota(Vec3 offset)
    {
        float f = Vec3.Dot(offset, anchor), l = Vec3.Dot(offset, Vec3.Cross(Vec3.Up, anchor));
        float b = Body * MathF.PI / 180;
        return new Vec3(-f * MathF.Sin(b) - l * MathF.Cos(b), f * MathF.Cos(b) - l * MathF.Sin(b), offset.y) * UnitsPerMeter;
    }

    // How far the head is from where first person started, in Dota units.
    public Vec3 Offset(Vec3 head) => ToDota(head - pivot);

    // The Source 2 camera of one headset eye. Unlike the flat view, it follows head position, roll and any pitch.
    public NativeEyeSlot Camera(Pose eye)
    {
        Vec3 at = Offset(eye.position), forward = ToDota(eye.Forward), right = ToDota(eye.Right), up = ToDota(eye.Up);
        const float degrees = 180 / MathF.PI;
        float horizontal = MathF.Sqrt(forward.x * forward.x + forward.y * forward.y);
        // At the poles yaw and roll share an axis. Preserve the eye baseline with zero roll.
        bool vertical = horizontal < UnitsPerMeter * 1e-5f;
        return new NativeEyeSlot
        {
            OffsetX = at.x, OffsetY = at.y, OffsetZ = at.z,
            PitchDeg = MathF.Atan2(-forward.z, horizontal) * degrees,
            YawDeg = (vertical ? MathF.Atan2(right.x, -right.y) : MathF.Atan2(forward.y, forward.x)) * degrees,
            RollDeg = vertical ? 0 : MathF.Atan2(-right.z, up.z) * degrees
        };
    }

    // Image plane of a first-person frame: camera-space vertices (x, y, -1) land at distance
    // meters along the frame's view, scaled by its projection.
    public Matrix Place(FramePose pose, Vec3 eye, float distance)
    {
        var forward = Direction(pose.Yaw, pose.Pitch);
        var right = Vec3.Cross(forward, Vec3.Up).Normalized;
        var up = Vec3.Cross(right, forward);
        float s = distance / pose.Focal;
        return new Matrix(
            right.x * s, right.y * s, right.z * s, 0,
            up.x * s, up.y * s, up.z * s, 0,
            -forward.x * distance, -forward.y * distance, -forward.z * distance, 0,
            eye.x, eye.y, eye.z, 1);
    }

    // Where a ray from a hand (origin, dir) lands on the first-person image plane (or sphere fallback).
    // Sending the direction from the eye to this point removes hand-to-eye parallax when aiming.
    public Vec3 AimPoint(FramePose? pose, Vec3 origin, Vec3 dir, Vec3 eye, float distance)
    {
        var d = dir.Normalized;
        if (pose is FramePose p)
        {
            var normal = Direction(p.Yaw, p.Pitch);
            float denom = Vec3.Dot(d, normal);
            if (denom > .15f)
            {
                float t = Vec3.Dot(eye + normal * distance - origin, normal) / denom;
                if (t > .2f && t < distance * 4) return origin + d * t;
            }
        }
        var m = origin - eye;
        float b = Vec3.Dot(m, d), c = Vec3.Dot(m, m) - distance * distance;
        float disc = b * b - c;
        if (disc >= 0)
        {
            float t = -b + MathF.Sqrt(disc);
            if (t > .2f) return origin + d * t;
        }
        return origin + d * distance;
    }

    public Panel Map(float aspect) => new(
        pivot + anchor * Distance - Vec3.Up * .12f,
        Vec3.Cross(anchor, Vec3.Up), Vec3.Up, anchor, Width, Width / aspect);
}

// A sword swing: the tip moves faster than Strike for two frames in a row, so a single
// tracking jump does not count, and the swing ends when the tip slows below Rest.
// Each swing gets its own id. The game counts at most one hit per swing.
sealed class Blade
{
    public const float Length = .85f, Grip = .06f, Strike = 2.2f, Rest = 1f;
    Vec3 hilt, tip, direction, startHilt, startTip;
    float resting;
    bool returning;
    bool has;
    int fast;

    public int Id { get; private set; }
    public bool Active { get; private set; }

    public void Reset()
    {
        has = returning = false;
        resting = 0;
        fast = 0;
        Active = false;
    }

    // True while swinging. Outputs the blade of the previous frame for the sweep.
    public bool Step(Vec3 newHilt, Vec3 newTip, float dt, out Vec3 lastHilt, out Vec3 lastTip)
    {
        lastHilt = hilt;
        lastTip = tip;
        bool had = has;
        var delta = newTip - tip;
        float speed = had && dt > 0 ? delta.Magnitude / dt : 0;
        hilt = newHilt;
        tip = newTip;
        has = true;
        if (!had) return false;
        if (speed < Rest)
        {
            resting += dt;
            if (resting >= .08f) returning = false;
            Active = false;
            fast = 0;
            return false;
        }
        resting = 0;
        if ((Active || fast > 0) && Vec3.Dot(direction, delta.Normalized) < -.5f)
        {
            Active = false;
            fast = 0;
        }
        direction = delta.Normalized;
        if (Active) return true;
        if (speed < Strike) { fast = 0; return false; }
        if (fast++ == 0)
        {
            startHilt = lastHilt;
            startTip = lastTip;
            return false;
        }
        // Use net travel, not accumulated jitter. Include the wind-up in the first sweep.
        if (returning && (tip - startTip).Magnitude < .35f) return false;
        lastHilt = startHilt;
        lastTip = startTip;
        Active = returning = true;
        Id++;
        return Active;
    }
}
