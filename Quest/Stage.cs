using StereoKit;
using static System.FormattableString;

namespace QuestRange;

sealed class Stage
{
    // First-person frames sit on a plane this far along the view they were rendered with,
    // fixed in the room. Head turns need no new game frame. Hands and weapons draw in front.
    const float Screen = 3;
    // Older frames fill the periphery during fast turns, dimmed, for this long.
    const long Fade = 450;
    readonly Workshop link;
    readonly Capture capture;
    readonly Material map = Material.Unlit.Copy();
    readonly Dictionary<Tex, Material> views = [];
    readonly Mesh plane;
    readonly Material steel = Lit(new Color(.82f, .85f, .9f)), brass = Lit(new Color(.8f, .6f, .25f)),
        leather = Lit(new Color(.28f, .17f, .1f));
    readonly Bow bow = new();
    readonly Look look = new();
    readonly Blade blade = new();
    readonly float aspect;
    Panel panel;
    double moveAt;
    bool moving, pressed, turning, eye, entered;
    static readonly Color32 Gold = new(255, 190, 77, 255);
    static readonly Color32 Cyan = new(66, 243, 222, 255);
    // Heroes the map view switches to with the right ray: a sword for melee heroes, a bow for the two archers.
    internal static readonly (string Name, string Label, int Id)[] Roster =
    [
        ("juggernaut", "JUGGERNAUT", 8), ("sven", "SVEN", 18), ("phantom_assassin", "PHANTOM ASSASSIN", 44),
        ("legion_commander", "LEGION COMMANDER", 104), ("drow_ranger", "DROW RANGER", 6), ("windrunner", "WINDRANGER", 21),
    ];

    static Material Lit(Color color)
    {
        var material = Material.Default.Copy();
        material[MatParamName.ColorTint] = color;
        return material;
    }

    // Camera-space image plane: x right, y up, one unit ahead. The top rows hold the pose stamp.
    static Mesh Plane(float aspect)
    {
        const float crop = .015f;
        (float U, float V)[] corners = [(0, crop), (1, crop), (1, 1), (0, 1)];
        var verts = corners.Select(c => new Vertex(new Vec3(c.U - .5f, (.5f - c.V) / aspect, -1), Vec3.UnitZ, new Vec2(c.U, c.V))).ToArray();
        var mesh = new Mesh();
        mesh.SetData(verts, [0, 2, 1, 0, 3, 2]);
        return mesh;
    }

    public Stage(Capture capture, Workshop link)
    {
        this.capture = capture;
        var texture = capture.Texture;
        this.link = link;
        aspect = (float)texture.Width / texture.Height;
        plane = Plane(aspect);
        map[MatParamName.DiffuseTex] = texture;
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

    // A row of hero buttons under the map.
    Panel Bar => panel with { Center = panel.Center - panel.Up * (panel.Height / 2 + .15f), Height = .18f };

    static int Cell(Vec2 uv) => Math.Min((int)(uv.x * Roster.Length), Roster.Length - 1);

    void DrawRoster(int hero, int hover)
    {
        var bar = Bar;
        float width = bar.Width / Roster.Length;
        for (int i = 0; i < Roster.Length; i++)
        {
            var center = bar.Center + bar.Right * ((i + .5f) * width - bar.Width / 2);
            Color color = i == hover ? new Color(.1f, .45f, .42f) : Roster[i].Id == hero ? new Color(.5f, .36f, .1f) : new Color(.1f, .1f, .12f);
            Mesh.Quad.Draw(Material.Unlit, Matrix.TRS(center - bar.Forward * .004f, bar.Facing, new Vec3(width - .02f, bar.Height, 1)), color);
            Text.Add(Roster[i].Label, Matrix.TRS(center - bar.Forward * .01f, bar.Facing, 1.3f));
        }
    }

    void ResetHands()
    {
        bow.Reset();
        blade.Reset();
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
        string hands = state.Kind == Kind.Blade ? "CUT THROUGH THE ENEMY" : state.Rapid > 0 ? "DRAW AT BOW" : phase.ToString().ToUpperInvariant();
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

    Material View(Tex texture)
    {
        if (!views.TryGetValue(texture, out var material))
        {
            material = Material.Unlit.Copy();
            material[MatParamName.DiffuseTex] = texture;
            material.FaceCull = Cull.None;
            views[texture] = material;
        }
        return material;
    }

    // Newest frame in front, older ones behind it and dimmed. Returns how many were drawn.
    int DrawFrames(Vec3 eye)
    {
        long now = Capture.Now;
        int shown = 0;
        foreach (var frame in capture.Frames())
        {
            long age = now - frame.Time;
            if (shown > 0 && age > Fade) break;
            var material = View(frame.Texture);
            float shade = shown == 0 ? 1 : .55f + .3f * (1 - (float)age / Fade);
            material[MatParamName.ColorTint] = new Color(shade, shade, shade);
            plane.Draw(material, look.Place(frame.Pose, eye, Screen + .08f * shown));
            shown++;
        }
        return shown;
    }

    public void Draw(State state)
    {
        var right = Input.Controller(Handed.Right);
        var left = Input.Controller(Handed.Left);
        var head = Input.Head;
        if (state.Eye != eye)
        {
            // Lua turns the camera to the hero's facing. Start the room anchor from the current gaze.
            eye = state.Eye;
            ResetHands();
            capture.Forget();
            if (eye) entered = look.Enter(head, state.Yaw);
            else Recenter();
        }
        if (eye && !entered) entered = look.Enter(head, state.Yaw);
        if (!eye && panel.Width == 0) Recenter();
        if (left.IsX2JustPressed)
        {
            if (eye) look.Recenter(head);
            else Recenter();
        }
        bool tracked = right.IsTracked && left.IsTracked;
        if (right.IsTracked && right.IsX2JustPressed)
        {
            StopMoving();
            capture.Focus();
            link.Send("view");
            return;
        }
        var status = Status(state, tracked, bow.Phase);
        var facing = Quat.LookAt(Vec3.Zero, -head.Forward, head.Up);
        if (eye)
        {
            if (!entered) return;
            if (look.Step(head.Forward, Time.Total) is string command) link.Send(command);
            if (DrawFrames(head.position) == 0)
            {
                Text.Add("WAITING FOR GAME    /    B  MAP", Matrix.TRS(head.position + head.Forward, facing, 1));
                ResetHands();
                StopMoving();
                return;
            }
            AttackMeter(state.Attack, head);
            Text.Add(status, Matrix.TRS(head.position + head.Forward * 1.15f - head.Up * .24f, facing, .82f));
        }
        else
        {
            if (panel.Width == 0) return;
            Mesh.Quad.Draw(map, Matrix.TRS(panel.Center, panel.Facing, new Vec3(panel.Width, panel.Height, 1)));
            Text.Add(status, Matrix.TRS(panel.Center + panel.Up * (panel.Height / 2 + .07f), panel.Facing, 2.1f));
            var hover = tracked ? Bar.Intersect(right.aim.position, right.aim.Forward) : null;
            DrawRoster(state.Hero, hover is Vec2 cell ? Cell(cell) : -1);
        }
        if (!tracked)
        {
            ResetHands();
            pressed = true;
            StopMoving();
            return;
        }
        if (eye && right.IsX1JustPressed) link.Send("rapid");
        var turn = Stick(right);
        if (eye && !turning && Math.Abs(turn.x) > .7f)
        {
            look.Turn(turn.x > 0 ? 1 : -1);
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

        if (eye && state.Kind == Kind.Blade)
        {
            Melee(right, head, state.Attack);
            pressed = right.trigger > .25f;
            return;
        }
        if (eye && state.Kind == Kind.Bow)
        {
            var (shot, aim) = Archery(left, right, state, head);
            if (shot)
            {
                if (aim is Vec3 d)
                {
                    var (yaw, pitch) = look.Angles(d);
                    link.Send(Invariant($"shot {yaw:F1} {pitch:F1}"));
                }
                else link.Send("miss");
            }
            return;
        }
        bow.Reset();
        bool fire = !pressed && right.trigger > .7f;
        if (right.trigger > .7f) pressed = true;
        if (right.trigger < .25f) pressed = false;
        var bar = Bar;
        if (bar.Intersect(right.aim.position, right.aim.Forward) is Vec2 pick)
        {
            Lines.Add(right.aim.position, bar.Point(pick), Cyan, .003f);
            if (fire) link.Send($"hero {Roster[Cell(pick)].Name}");
            return;
        }
        var at = panel.Intersect(right.aim.position, right.aim.Forward);
        if (at is not Vec2 uv) return;
        var point = panel.Point(uv);
        Lines.Add(right.aim.position, point, Cyan, .003f);
        Lines.Add(point - panel.Right * .019f, point + panel.Right * .019f, Gold, .004f);
        Lines.Add(point - panel.Up * .019f, point + panel.Up * .019f, Gold, .004f);
        if (fire) link.Send(Invariant($"click {uv.x:F5} {uv.y:F5}"));
    }

    (bool Fire, Vec3? Aim) Archery(Controller left, Controller right, State state, Pose head)
    {
        var side = new Vec3(head.Right.x, 0, head.Right.z).Normalized;
        var ahead = Vec3.Cross(Vec3.Up, side);
        var shoulder = head.position + side * .21f - Vec3.Up * .13f - ahead * .07f;
        bool rapid = state.Rapid > 0;
        var l = left.pose.position;
        var r = right.pose.position;
        var delta = l - r;
        bool fire = bow.Step(right.trigger, (r - shoulder).Magnitude < .24f, delta.Magnitude, rapid);
        bool drawing = bow.Phase == Phase.Draw;
        DrawBow(left, drawing ? r : null);
        if (drawing) Lines.Add(l, l + delta.Normalized * 2.5f, rapid ? Gold : Cyan, .002f);
        return (fire, fire || drawing ? delta : null);
    }

    // The limbs run along the left grip and bend toward the target. The string follows a drawing right hand.
    internal void DrawBow(Controller left, Vec3? nock)
    {
        var grip = left.pose;
        var bend = left.aim.Forward;
        Vec3 Limb(float s) => grip.position + grip.Forward * (s * .6f) + bend * (.13f * (1 - s * s));
        for (int i = 0; i < 12; i++)
            Lines.Add(Limb(i / 6f - 1), Limb((i + 1) / 6f - 1), new Color32(120, 78, 40, 255), .016f);
        Vec3 top = Limb(1), bottom = Limb(-1);
        var middle = nock ?? (top + bottom) * .5f;
        Lines.Add(top, middle, new Color32(230, 230, 220, 255), .002f);
        Lines.Add(middle, bottom, new Color32(230, 230, 220, 255), .002f);
    }

    // The handle runs along -Z of the grip pose, out of the top of the fist. The edge points along +Y.
    internal void DrawSword(Pose grip, Attack attack)
    {
        Matrix Part(float along, Vec3 size) => Matrix.TRS(grip.position + grip.Forward * along, grip.orientation, size);
        bool struck = attack.Result == "Attack", early = attack.Result == "Early";
        steel[MatParamName.ColorTint] = struck ? new Color(.45f, 1.4f, 1.3f) : early ? new Color(1.3f, .45f, .35f) : new Color(.82f, .85f, .9f);
        Mesh.Cube.Draw(leather, Part(-.02f, new Vec3(.03f, .03f, .16f)));
        Mesh.Cube.Draw(brass, Part(Blade.Grip, new Vec3(.03f, .17f, .025f)));
        Mesh.Cube.Draw(steel, Part(Blade.Grip + Blade.Length / 2, new Vec3(.009f, .045f, Blade.Length)));
    }

    // Every frame of a fast swing sends the blade of the last frame and of this one, relative to
    // the eye in Dota units. The game strikes the first enemy the blade passes over within reach.
    void Melee(Controller right, Pose head, Attack attack)
    {
        var grip = right.pose;
        DrawSword(grip, attack);
        var hilt = grip.position + grip.Forward * Blade.Grip;
        var tip = hilt + grip.Forward * Blade.Length;
        float dt = Math.Max(Time.Stepf, 1f / 240);
        if (!blade.Step(hilt, tip, dt, out var lastHilt, out var lastTip)) return;
        var points = new[] { lastHilt, lastTip, hilt, tip }.Select(p => look.ToDota(p - head.position));
        link.Send($"blade {blade.Id} " + string.Join(" ", points.Select(p => Invariant($"{p.x:F1} {p.y:F1} {p.z:F1}"))));
    }
}
