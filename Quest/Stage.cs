using StereoKit;
using static System.FormattableString;

namespace QuestRange;

sealed class Stage
{
    readonly Workshop link;
    readonly Material material = Material.Unlit.Copy();
    readonly Bow bow = new();
    readonly Props props = new();
    readonly Look look = new();
    readonly Swing blade = new(Swing.Blade), fist = new(Swing.Fist);
    readonly Queue<Vec3> trail = new();
    readonly float aspect;
    Panel panel;
    double moveAt, flashUntil;
    bool moving, pressed, turning, eye;
    int hero;
    static readonly Color32 Gold = new(255, 190, 77, 255);
    static readonly Color32 Cyan = new(66, 243, 222, 255);

    public Stage(Tex texture, Workshop link)
    {
        this.link = link;
        aspect = (float)texture.Width / texture.Height;
        material[MatParamName.DiffuseTex] = texture;
        Renderer.EnableSky = false;
        Renderer.ClearColor = new Color(.006f, .012f, .025f);
        Renderer.SkyLight = SphericalHarmonics.FromLights([
            new SHLight { directionTo = new Vec3(-.4f, 1, .6f).Normalized, color = new Color(1.6f, 1.5f, 1.4f) },
            new SHLight { directionTo = new Vec3(.5f, -.3f, -.6f).Normalized, color = new Color(.35f, .45f, .6f) }
        ]);
        Input.HandVisible(Handed.Left, true);
        Input.HandVisible(Handed.Right, true);
    }

    // On the headset the stick X axis arrives mirrored: pushing right moved the hero left.
    internal static Vec2 Stick(Controller controller) => new(-controller.stick.x, controller.stick.y);

    void Recenter()
    {
        if (!look.Reset(Input.Head)) return;
        panel = look.Place(0, Look.Level, aspect);
        bow.Reset();
    }

    void ResetHands()
    {
        bow.Reset();
        blade.Reset();
        fist.Reset();
        trail.Clear();
    }

    void StopMoving()
    {
        if (moving) link.Send("stop");
        moving = false;
    }

    static string Status(State state, bool tracked, Phase phase)
    {
        if (!tracked) return "TRACKING LOST";
        if (!state.Eye) return "TACTICAL    /    RT  ORDER        B  VIEW";
        string skill = state.Kind == Kind.Blade ? "FRENZY" : "RAPID";
        string timer = state.Rapid > 0 ? $"{skill}   {state.Rapid}s"
            : state.Cooldown > 0 ? $"{skill} IN {state.Cooldown}s" : $"A  {skill}";
        string hands = state.Kind == Kind.Blade ? "SWING TO STRIKE" : state.Rapid > 0 ? "DRAW AT BOW" : phase.ToString().ToUpperInvariant();
        return $"{hands}    /    {timer}    /    B  MAP";
    }

    public void Draw(State state)
    {
        var right = Input.Controller(Handed.Right);
        var left = Input.Controller(Handed.Left);
        if (state.Hero != hero && state.Hero > 0) props.Dress(hero = state.Hero);
        if (state.Eye != eye)
        {
            // Lua resets the head angles when the view changes. Start from the current gaze.
            eye = state.Eye;
            ResetHands();
            Recenter();
        }
        if (panel.Width == 0) Recenter();
        if (left.IsX2JustPressed)
        {
            // Lua folds the head yaw into the body yaw, so the camera does not jump.
            if (eye) { if (look.Reset(Input.Head, look.Pitch)) link.Send("fold"); }
            else Recenter();
        }
        if (panel.Width == 0) return;
        if (eye)
        {
            if (look.Step(Input.Head.Forward, Time.Total) is string command) link.Send(command);
            panel = look.Follow(Time.Total, aspect);
        }
        var face = panel.Facing;
        Mesh.Quad.Draw(material, Matrix.TRS(panel.Center, face, new Vec3(panel.Width, panel.Height, 1)));
        bool tracked = right.IsTracked && left.IsTracked;
        Text.Add(Status(state, tracked, bow.Phase), Matrix.TRS(panel.Center + panel.Up * (panel.Height / 2 + .07f), face, 2.1f));
        if (!tracked)
        {
            ResetHands();
            pressed = true;
            StopMoving();
            return;
        }
        if (right.IsX2JustPressed) link.Send("view");
        if (state.Eye && right.IsX1JustPressed) link.Send("rapid");
        var turn = Stick(right);
        if (state.Eye && !turning && Math.Abs(turn.x) > .7f)
        {
            link.Send(turn.x > 0 ? "turn 1" : "turn -1");
            turning = true;
        }
        if (Math.Abs(turn.x) < .3f) turning = false;
        var walk = Stick(left);
        if (walk.Magnitude > .2f)
        {
            if (Time.Total >= moveAt)
            {
                var dir = walk.Normalized;
                link.Send(Invariant($"move {dir.x:F4} {dir.y:F4}"));
                moving = true;
                moveAt = Time.Total + .09;
            }
        }
        else StopMoving();

        if (state.Eye && state.Kind == Kind.Blade)
        {
            Melee(left, right, state);
            pressed = right.trigger > .25f;
            return;
        }
        bool fire;
        Vec2? aim;
        if (state.Eye && state.Kind == Kind.Bow) (fire, aim) = Archery(left, right, state);
        else
        {
            bow.Reset();
            aim = panel.Intersect(right.aim.position, right.aim.Forward);
            fire = !pressed && right.trigger > .7f;
            if (aim is Vec2 p) Lines.Add(right.aim.position, panel.Point(p), Cyan, .003f);
        }
        if (right.trigger > .7f) pressed = true;
        if (right.trigger < .25f) pressed = false;
        if (aim is Vec2 uv)
        {
            var point = panel.Point(uv);
            Lines.Add(point - panel.Right * .019f, point + panel.Right * .019f, Gold, .004f);
            Lines.Add(point - panel.Up * .019f, point + panel.Up * .019f, Gold, .004f);
            if (fire) link.Send(Invariant($"{(state.Eye ? "shot" : "click")} {uv.x:F5} {uv.y:F5}"));
        }
    }

    (bool Fire, Vec2? Aim) Archery(Controller left, Controller right, State state)
    {
        var head = Input.Head;
        var side = new Vec3(head.Right.x, 0, head.Right.z).Normalized;
        var ahead = Vec3.Cross(Vec3.Up, side);
        var shoulder = head.position + side * .21f - Vec3.Up * .13f - ahead * .07f;
        bool rapid = state.Rapid > 0;
        props.Quiver(shoulder, rapid);
        var l = left.pose.position;
        var r = right.pose.position;
        var delta = l - r;
        bool fire = bow.Step(right.trigger, (r - shoulder).Magnitude < .24f, delta.Magnitude, rapid);
        props.Bow(left.pose, bow.Phase == Phase.Draw ? r : null, rapid);
        if (bow.Phase == Phase.Arrow) props.Arrow(r, right.pose.Forward, rapid);
        if (bow.Phase == Phase.Draw && delta.Magnitude > .01f) props.Arrow(r, delta.Normalized, rapid);
        return (fire, (fire || bow.Phase == Phase.Draw) ? panel.Intersect(l, delta) : null);
    }

    void Melee(Controller left, Controller right, State state)
    {
        float dt = Math.Max(Time.Stepf, 1f / 240);
        var tip = Props.SwordTip(right.pose);
        bool hit = blade.Step(tip, dt) | fist.Step(left.pose.position, dt);
        if (hit)
        {
            link.Send("swing");
            flashUntil = Time.Total + .15;
        }
        trail.Enqueue(tip);
        while (trail.Count > 10) trail.Dequeue();
        Props.Trail(trail.ToArray(), blade.Speed);
        props.Sword(right.pose, Time.Total < flashUntil || state.Rapid > 0);
    }
}
