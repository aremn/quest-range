using StereoKit;
using static System.FormattableString;

namespace QuestRange;

sealed class Stage
{
    readonly Workshop link;
    readonly Material material = Material.Unlit.Copy();
    readonly Bow bow = new();
    readonly Capture capture;
    readonly Material stereo = StereoMaterial();
    readonly Look look = new();
    readonly Swing blade = new(Swing.Blade), fist = new(Swing.Fist);
    readonly float aspect;
    Panel panel;
    double moveAt;
    bool moving, pressed, turning, eye;
    int displayed;
    static readonly Color32 Gold = new(255, 190, 77, 255);
    static readonly Color32 Cyan = new(66, 243, 222, 255);

    internal static Material StereoMaterial()
    {
        using var data = typeof(Stage).Assembly.GetManifestResourceStream("Stereo.sks")
            ?? throw new InvalidDataException("Missing stereo shader");
        var bytes = new byte[data.Length];
        data.ReadExactly(bytes);
        var shader = Shader.FromMemory(bytes) ?? throw new InvalidDataException("Invalid stereo shader");
        return new Material(shader) { FaceCull = Cull.None, DepthWrite = false };
    }

    public Stage(Capture capture, Workshop link)
    {
        this.capture = capture;
        var texture = capture.Texture;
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
        panel = look.Map(aspect);
        bow.Reset();
    }

    void ResetHands()
    {
        bow.Reset();
        blade.Reset();
        fist.Reset();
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

    static void AttackMeter(Attack attack, Pose head)
    {
        long now = Environment.TickCount64;
        int ms = attack.Remaining(now);
        bool denied = attack.Lock != "Free" || attack.Result is "Miss" or "Range" || (ms > 0 && attack.Result == "Early");
        Color32 tint = denied ? new Color32(255, 100, 78, 255) : ms == 0 ? Cyan : Gold;
        float fill = ms == 0 ? 1 : 1 - (float)ms / attack.PeriodMs;
        var at = head.position + head.Forward * 1.15f - head.Up * .205f;
        var facing = Quat.LookAt(Vec3.Zero, -head.Forward, head.Up);
        var span = head.Right * .22f;
        var start = at - span * .5f;
        Lines.Add(start, start + span, new Color32(22, 26, 31, 255), .012f);
        if (fill > .001f)
        {
            var front = start - head.Forward * .004f;
            Lines.Add(front, front + span * fill, tint, .007f);
        }
        var textColor = new Color(tint.r / 255f, tint.g / 255f, tint.b / 255f);
        Text.Add(attack.Label(now), Matrix.TRS(at + head.Up * .024f, facing, 1.1f), textColor);
    }

    public void Draw(State state)
    {
        var right = Input.Controller(Handed.Right);
        var left = Input.Controller(Handed.Left);
        if (state.Eye != eye)
        {
            // Lua resets the head angles when the view changes. Start from the current gaze.
            eye = state.Eye;
            Input.HandVisible(Handed.Left, !eye);
            Input.HandVisible(Handed.Right, !eye);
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
        bool tracked = right.IsTracked && left.IsTracked;
        if (right.IsTracked && right.IsX2JustPressed)
        {
            StopMoving();
            link.Send("view");
            return;
        }
        var head = Input.Head;
        var status = Status(state, tracked, bow.Phase);
        if (eye)
        {
            if (look.Step(head.Forward, Time.Total) is string command) link.Send(command);
            var pairs = capture.Stereo;
            var facing = Quat.LookAt(Vec3.Zero, -head.Forward, head.Up);
            if (!pairs.Fresh(Capture.Now))
            {
                Text.Add("WAITING FOR STEREO    /    B  MAP", Matrix.TRS(head.position + head.Forward, facing, 1));
                ResetHands();
                StopMoving();
                return;
            }
            if (displayed != pairs.Count)
            {
                stereo["leftEye"] = capture.Left;
                stereo["rightEye"] = capture.Right;
                stereo["lens"] = new Vec4(pairs.Focal, pairs.Focal * aspect, 0, 0);
                displayed = pairs.Count;
            }
            Mesh.Quad.Draw(stereo, Matrix.T(head.position + head.Forward));
            // Aim rays use the same angular scale as the two camera projections.
            float width = Look.Distance / pairs.Focal;
            panel = new Panel(head.position + head.Forward * Look.Distance, head.Right, head.Up, head.Forward,
                width, width / aspect);
            AttackMeter(state.Attack, head);
            Text.Add(status, Matrix.TRS(head.position + head.Forward * 1.15f - head.Up * .24f, facing, .82f));
        }
        else
        {
            Mesh.Quad.Draw(material, Matrix.TRS(panel.Center, panel.Facing, new Vec3(panel.Width, panel.Height, 1)));
            Text.Add(status, Matrix.TRS(panel.Center + panel.Up * (panel.Height / 2 + .07f), panel.Facing, 2.1f));
        }
        if (!tracked)
        {
            ResetHands();
            pressed = true;
            StopMoving();
            return;
        }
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
            Melee(left, right);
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
        if (fire && aim == null && state.Eye) link.Send("miss");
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
        var l = left.pose.position;
        var r = right.pose.position;
        var delta = l - r;
        bool fire = bow.Step(right.trigger, (r - shoulder).Magnitude < .24f, delta.Magnitude, rapid);
        if (bow.Phase == Phase.Draw) Lines.Add(r, l, rapid ? Gold : Cyan, .002f);
        return (fire, (fire || bow.Phase == Phase.Draw) ? panel.Intersect(l, delta) : null);
    }

    void Melee(Controller left, Controller right)
    {
        float dt = Math.Max(Time.Stepf, 1f / 240);
        var tip = right.pose.position + right.pose.Forward * .88f;
        bool swing = blade.Step(tip, dt) | fist.Step(left.pose.position, dt);
        if (swing) link.Send("swing");
    }
}
