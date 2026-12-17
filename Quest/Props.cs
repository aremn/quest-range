using StereoKit;

namespace QuestRange;

// Lit meshes for what the hero holds. Controller grip poses follow OpenXR:
// Forward runs through the fist from the little finger to the thumb, and Up
// points out of the knuckles. A bow handle and a sword blade lie along Forward.
sealed class Props
{
    static readonly Color Gold = new(1, .75f, .3f), Steel = new(.78f, .8f, .86f), Leather = new(.28f, .18f, .11f);
    readonly Mesh rod = Mesh.GenerateCylinder(1, 1, Vec3.Forward, 12);
    readonly Material lit = Material.Default;
    readonly Material skin = Material.Default.Copy();
    Color wood = new(.45f, .3f, .16f), trim = new(.2f, .45f, .25f), cord = new(.95f, .92f, .8f);

    // Hand colour and bow finish per hero.
    public void Dress(int hero)
    {
        Color hand;
        (hand, wood, trim, cord) = hero switch
        {
            6 => (new Color(.6f, .7f, .84f), new Color(.62f, .74f, .86f), new Color(.2f, .3f, .52f), new Color(.75f, .95f, 1f)),
            21 => (new Color(.94f, .78f, .66f), new Color(.45f, .3f, .16f), new Color(.2f, .45f, .25f), new Color(.95f, .92f, .8f)),
            8 => (new Color(.78f, .55f, .38f), wood, new Color(.55f, .12f, .1f), cord),
            _ => (new Color(.85f, .7f, .58f), wood, new Color(.35f, .35f, .38f), cord)
        };
        skin[MatParamName.ColorTint] = hand;
        Input.HandMaterial(Handed.Max, skin);
    }

    static Quat Orient(Vec3 forward, Vec3 up) => Quat.LookAt(Vec3.Zero, forward, up);
    static Quat Orient(Vec3 forward) => Orient(forward, Math.Abs(forward.y) > .9f ? Vec3.Forward : Vec3.Up);

    public void Rod(Vec3 a, Vec3 b, float width, Color color)
    {
        Vec3 d = b - a;
        float length = d.Magnitude;
        if (length < 1e-4f) return;
        rod.Draw(lit, Matrix.TRS((a + b) * .5f, Orient(d / length), new Vec3(width, width, length)), color, RenderLayer.Layer0);
    }

    void Box(Vec3 at, Quat rotation, Vec3 size, Color color) =>
        Mesh.Cube.Draw(lit, Matrix.TRS(at, rotation, size), color, RenderLayer.Layer0);

    // Recurve limbs bend back toward the archer. The string meets the nock while drawing.
    public void Bow(Pose grip, Vec3? nock, bool glow)
    {
        Vec3 axis = grip.Forward, back = -grip.Up, p = grip.position;
        Vec3 At(float s) => p + axis * (.43f * s) + back * (.09f * s * s - .03f * s * s * s * s);
        const int n = 8;
        for (int i = -n; i < n; i++)
        {
            float s0 = (float)i / n, s1 = (float)(i + 1) / n;
            Rod(At(s0), At(s1), .03f - .018f * Math.Max(Math.Abs(s0), Math.Abs(s1)), glow ? Gold : wood);
        }
        Rod(p - axis * .065f, p + axis * .065f, .038f, trim);
        Vec3 top = At(1), bottom = At(-1);
        Color32 line = cord;
        if (nock is Vec3 k)
        {
            Lines.Add(top, k, line, .004f);
            Lines.Add(k, bottom, line, .004f);
        }
        else Lines.Add(top, bottom, line, .004f);
    }

    public void Arrow(Vec3 nock, Vec3 direction, bool glow)
    {
        var q = Orient(direction);
        var tip = nock + direction * .74f;
        Rod(nock, tip, .009f, glow ? Gold : wood);
        Box(tip + direction * .025f, q, new Vec3(.016f, .016f, .05f), Steel);
        Box(nock + direction * .07f, q, new Vec3(.002f, .03f, .09f), trim);
        Box(nock + direction * .07f, q, new Vec3(.03f, .002f, .09f), trim);
    }

    public void Quiver(Vec3 top, bool glow) => Rod(top, top - Vec3.Up * .3f, .07f, glow ? Gold : Leather);

    public static Vec3 SwordTip(Pose grip) => grip.position + grip.Forward * .88f;

    public void Sword(Pose grip, bool glow)
    {
        Vec3 axis = grip.Forward, p = grip.position;
        var q = Orient(axis, grip.Up);
        Rod(p - axis * .1f, p + axis * .085f, .032f, Leather);
        Mesh.Sphere.Draw(lit, Matrix.TRS(p - axis * .11f, Quat.Identity, Vec3.One * .045f), trim, RenderLayer.Layer0);
        Box(p + axis * .095f, q, new Vec3(.03f, .2f, .028f), trim);
        Box(p + axis * .5f, q, new Vec3(.008f, .055f, .8f), glow ? Gold : Steel);
    }

    public static void Trail(IReadOnlyList<Vec3> points, float speed)
    {
        if (speed < Swing.Rest || points.Count < 2) return;
        byte alpha = (byte)Math.Clamp(speed * 40, 0, 200);
        for (int i = 1; i < points.Count; i++)
            Lines.Add(points[i - 1], points[i], new Color32(255, 220, 150, (byte)(alpha * i / points.Count)), .02f);
    }
}
