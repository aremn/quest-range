using StereoKit;
using static System.FormattableString;

namespace QuestRange;

sealed class Stage : IDisposable
{
    // First-person frames sit on a plane this far along the view they were rendered with,
    // fixed in the room. Head turns need no new game frame. Hands and weapons draw in front.
    const float Screen = 3;
    // Older frames fill the periphery during fast turns, dimmed, for this long.
    const long Fade = 450;
    readonly Workshop link;
    readonly Capture capture;
    readonly NativePoseBridge bridge = new();
    WorldLayer? world;
    double focusAt;
    readonly Material map = Material.Unlit.Copy();
    readonly Dictionary<Tex, Material> views = [];
    readonly Mesh plane, bladeMesh = BuildBladeMesh();
    readonly Dictionary<int, HeroRig> rigs = LoadHeroes();
    internal static Dictionary<int, HeroRig> LoadHeroes() => Roster.Where(h => h.Id is 8 or 6 or 21)
        .ToDictionary(h => h.Id, h => new HeroRig(Path.Combine(AppContext.BaseDirectory, "Heroes", h.Name + ".glb")));
    HeroRig? rig;
    readonly Material steel = Lit(new Color(.82f, .85f, .9f)), brass = Lit(new Color(.8f, .6f, .25f)),
        leather = Lit(new Color(.28f, .17f, .1f));
    readonly Sound impact = Sound.Generate(t => MathF.Exp(-35 * t) *
        (.65f * MathF.Sin(2 * MathF.PI * (210 - 900 * t) * t) + .25f * MathF.Sin(8200 * t)), .13f);
    readonly Sound release = Sound.Generate(t => MathF.Exp(-27 * t) *
        MathF.Sin(2 * MathF.PI * (540 - 1700 * t) * t), .16f);
    double contactUntil;
    readonly Bow bow = new();
    Vec3 arrowStart, arrowDirection;
    float arrowRange = 7f;
    double releasedAt = double.NegativeInfinity;
    readonly Look look = new();
    readonly Blade blade = new();
    readonly Queue<Vec3> trail = new();
    readonly float aspect;
    Panel panel;
    readonly Walk walk = new();
    bool pressed, turning, eye, entered, inspecting;
    static readonly Color Background = new(.006f, .012f, .025f);
    static readonly Color32 Gold = new(255, 190, 77, 255);
    static readonly Color32 Cyan = new(66, 243, 222, 255);
    static readonly Color32 LockGreen = new(76, 245, 130, 255);
    static readonly Color32 WarnRed = new(255, 92, 74, 255);
    readonly Material barQuad = BarMaterial();

    static Material BarMaterial()
    {
        var m = Material.Unlit.Copy();
        m.FaceCull = Cull.None;
        return m;
    }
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

    // Camera-space image plane: x right, y up, one unit ahead. The top strip holds the pose stamp and top icons.
    internal static Mesh Plane(float aspect)
    {
        const float crop = .036f;
        (float U, float V)[] corners = [(0, crop), (1, crop), (1, 1), (0, 1)];
        var verts = corners.Select(c => new Vertex(new Vec3(c.U - .5f, (.5f - c.V) / aspect, -1), Vec3.UnitZ, new Vec2(c.U, c.V))).ToArray();
        var mesh = new Mesh();
        mesh.SetData(verts, [0, 2, 1, 0, 3, 2]);
        return mesh;
    }

    // Tapered diamond-section blade along -Z (grip.Forward), edge along +/-Y.
    static Mesh BuildBladeMesh()
    {
        float mid = -Blade.Length * .82f, tip = -Blade.Length;
        Vec3[] ring0 = [new(0, .026f, 0), new(.007f, 0, 0), new(0, -.026f, 0), new(-.007f, 0, 0)];
        Vec3[] ring1 = [new(0, .018f, mid), new(.005f, 0, mid), new(0, -.018f, mid), new(-.005f, 0, mid)];
        var point = new Vec3(0, 0, tip);
        var verts = new List<Vertex>();
        var inds = new List<uint>();
        void Tri(Vec3 a, Vec3 b, Vec3 c)
        {
            var n = Vec3.Cross(b - a, c - a).Normalized;
            uint i = (uint)verts.Count;
            verts.Add(new Vertex(a, n));
            verts.Add(new Vertex(b, n));
            verts.Add(new Vertex(c, n));
            inds.Add(i); inds.Add(i + 1); inds.Add(i + 2);
        }
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            Tri(ring0[i], ring0[j], ring1[i]);
            Tri(ring0[j], ring1[j], ring1[i]);
            Tri(ring1[i], ring1[j], point);
        }
        var mesh = new Mesh();
        mesh.SetData(verts.ToArray(), inds.ToArray());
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
        Renderer.ClearColor = Background;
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
        releasedAt = double.NegativeInfinity;
        blade.Reset();
        trail.Clear();
    }

    internal sealed class Walk
    {
        Vec2 last;
        double nextAt;

        public string? Step(Vec2 stick, double now)
        {
            if (stick.Magnitude <= .2f)
            {
                if (last.Magnitude == 0) return null;
                last = Vec2.Zero;
                return "stop";
            }
            var dir = stick.Normalized;
            // Repeat held input at 90 ms, but send a change of 45 degrees or more immediately.
            if (now < nextAt && dir.x * last.x + dir.y * last.y > .707107f) return null;
            last = dir;
            nextAt = now + .09;
            return Invariant($"move {dir.x:F4} {dir.y:F4}");
        }
    }

    void Move(Vec2 stick)
    {
        if (walk.Step(stick, Time.Total) is string command) link.Send(command);
    }

    static string Status(State state, bool tracked, Phase phase)
    {
        if (!tracked) return "TRACKING LOST";
        if (!state.Eye) return "TACTICAL    /    RT  ORDER        B  VIEW";
        string skill = state.Kind == Kind.Blade ? "FRENZY" : "RAPID";
        string timer = state.Rapid > 0 ? $"{skill}   {state.Rapid}s"
            : state.Cooldown > 0 ? $"{skill} IN {state.Cooldown}s" : $"A  {skill}";
        string hands = state.Kind == Kind.Blade ? "CUT THROUGH THE ENEMY" : phase == Phase.Draw ? "DRAW" : "RT AT STRING";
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

    public void Dispose()
    {
        world?.Dispose();
        bridge.Dispose();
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

    // Newest frame in front, older distinct-angle ones behind it and dimmed. Returns how many were drawn.
    int DrawFrames(Vec3 eye)
    {
        long now = Capture.Now;
        int shown = 0;
        Span<FramePose> drawn = stackalloc FramePose[Capture.History];
        foreach (var frame in capture.Frames())
        {
            long age = now - frame.Time;
            if (shown > 0 && age > Fade) break;
            bool redundant = false;
            for (int i = 0; i < shown; i++)
                if (Math.Abs(Look.Delta(frame.Pose.Yaw, drawn[i].Yaw)) < .8f
                    && Math.Abs(frame.Pose.Pitch - drawn[i].Pitch) < .8f) { redundant = true; break; }
            if (redundant) continue;
            var material = View(frame.Texture);
            float shade = shown == 0 ? 1 : .55f + .3f * (1 - (float)age / Fade);
            material[MatParamName.ColorTint] = new Color(shade, shade, shade);
            plane.Draw(material, look.Place(frame.Pose, eye, Screen + .08f * shown));
            drawn[shown++] = frame.Pose;
        }
        return shown;
    }

    // Draws the stereo world directly inside PrimaryStereo (single OpenXR projection layer).
    bool DrawWorld(Pose head)
    {
        if (world == null) return false;
        bool drawn = world.Submit(look, head);
        // A covered game window stops rendering. Bring it back without taking the headset off.
        if (world.Stalled && !capture.Focused && Time.Total >= focusAt)
        {
            capture.Focus();
            focusAt = Time.Total + 1;
        }
        return drawn;
    }

    // Crisp 3D world-space enemy health bars inside the headset (native Stereo skips Panorama UI).
    void DrawEnemyBars(Pose head, EnemySnapshot? snapshot, int lockedIndex)
    {
        if (snapshot == null || snapshot.Units.Length == 0) return;
        for (int i = 0; i < snapshot.Units.Length; i++)
        {
            var u = snapshot.Units[i];
            var basePos = look.FromDota(u.Offset);
            // Place the bar closely above the unit model, matching its world height.
            float lift = (Math.Min(u.Top, u.Kind == 2 ? 175f : u.Kind == 3 ? 280f : 120f) + 18f) / Look.UnitsPerMeter;
            var center = basePos + Vec3.Up * lift;
            var toBar = center - head.position;
            float dist = toBar.Magnitude;
            if (dist < .35f || dist > 26f || Vec3.Dot(toBar, head.Forward) <= 0) continue;
            var flat = new Vec3(toBar.x, 0, toBar.z);
            var forward = flat.Magnitude > .01f ? flat.Normalized : head.Forward;
            var facing = Quat.LookAt(Vec3.Zero, -forward, Vec3.Up);
            var right = Vec3.Cross(forward, Vec3.Up).Normalized;

            bool hero = u.Kind == 2;
            bool tower = u.Kind == 3;
            bool locked = i == lockedIndex;
            float w = hero ? Math.Clamp(dist * .125f, .34f, 1.30f)
                : tower ? Math.Clamp(dist * .135f, .42f, 1.50f)
                : Math.Clamp(dist * .082f, .22f, .82f);
            float h = w * (hero ? .165f : .155f);
            float pad = Math.Max(.006f, h * .14f);

            var frameColor = locked ? new Color(.30f, .96f, .51f)
                : hero ? new Color(.95f, .76f, .28f)
                : new Color(.08f, .09f, .11f);
            // Outer border, dark backing, then HP fill slightly toward the viewer to prevent z-fighting.
            Mesh.Quad.Draw(barQuad, Matrix.TRS(center + forward * .006f, facing, new Vec3(w + pad * 2, h + pad * 2, 1)), frameColor);
            Mesh.Quad.Draw(barQuad, Matrix.TRS(center + forward * .003f, facing, new Vec3(w, h, 1)), new Color(.06f, .07f, .09f));
            if (u.Hp > .001f)
            {
                float fillW = w * u.Hp;
                var fillCenter = center - right * ((w - fillW) * .5f);
                var fillColor = locked ? new Color(1f, .42f, .18f)
                    : hero ? new Color(.96f, .18f, .16f)
                    : tower ? new Color(.92f, .34f, .20f)
                    : new Color(.86f, .20f, .18f);
                Mesh.Quad.Draw(barQuad, Matrix.TRS(fillCenter, facing, new Vec3(fillW, h, 1)), fillColor);
            }
            if (hero)
            {
                // 3 subtle vertical segment ticks on hero bars for quick HP readability.
                for (int t = 1; t <= 3; t++)
                {
                    var tickPos = center + right * ((t * .25f - .5f) * w) - forward * .002f;
                    Mesh.Quad.Draw(barQuad, Matrix.TRS(tickPos, facing, new Vec3(pad * .7f, h, 1)), new Color(.05f, .05f, .07f));
                }
            }
        }
    }

    public void Draw(State state)
    {
        var right = Input.Controller(Handed.Right);
        var left = Input.Controller(Handed.Left);
        var head = Input.Head;
        if (link.TakeContact() && state.Eye)
        {
            contactUntil = Time.Total + .1;
            impact.Play(head.position + head.Forward * .65f, .5f);
        }
        var current = state.Eye ? rigs.GetValueOrDefault(state.Hero) : null;
        if (current != rig)
        {
            rig = current;
            Input.HandVisible(Handed.Left, rig == null);
            Input.HandVisible(Handed.Right, rig == null);
            ResetHands();
        }
        if (state.Eye != eye)
        {
            // Lua turns the camera to the hero's facing. Start the room anchor from the current gaze.
            eye = state.Eye;
            ResetHands();
            capture.Forget();
            world?.Enter();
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
        bool toggleView = right.IsTracked && right.IsX2JustPressed;
        if (toggleView)
        {
            Move(Vec2.Zero);
            capture.Focus();
            link.Send("view");
        }
        bool stereo = eye && bridge.Hooked;
        bool inspect = stereo && entered && tracked && left.IsX1Pressed && !toggleView;
        if (inspect != inspecting)
        {
            inspecting = inspect;
            ResetHands();
            Move(Vec2.Zero);
            Console.WriteLine(inspect ? "Stereo check: hands only" : "Stereo check: world restored");
        }
        if (tracked && !inspect)
        {
            var turn = Stick(right);
            if (eye && !turning && Math.Abs(turn.x) > .7f)
            {
                look.Turn(turn.x > 0 ? 1 : -1);
                turning = true;
            }
            if (Math.Abs(turn.x) < .3f) turning = false;
        }
        if (stereo && entered && !toggleView) (world ??= new WorldLayer(bridge)).Publish(look);
        else bridge.Idle();
        // Walking and health bars use the Panorama camera in both cases.
        // Send the current head pose before WGC's synchronous D3D11 Map can stall this thread.
        if (eye && entered && !toggleView && look.Step(head.Forward, Time.Total) is string command) link.Send(command);
        Renderer.ClearColor = Background;
        Renderer.EnableSky = false;
        if (inspect)
        {
            // Same meshes and controller poses, with no Dota layer or attack commands.
            rig?.Hands(left.pose, right.pose, head);
            if (state.Kind == Kind.Bow) rig!.Bow(left.pose, null, false);
            else if (rig != null) rig.Sword(right.pose);
            else DrawSword(right.pose);
            return;
        }
        if (!stereo)
        {
            capture.Update();
            if (!capture.Ready)
            {
                ResetHands();
                Move(Vec2.Zero);
                return;
            }
        }
        var status = Status(state, tracked, bow.Phase);
        var facing = Quat.LookAt(Vec3.Zero, -head.Forward, head.Up);
        if (eye)
        {
            if (!entered) return;
            if (!(stereo ? DrawWorld(head) : DrawFrames(head.position) > 0))
            {
                Text.Add("WAITING FOR GAME    /    B  MAP", Matrix.TRS(head.position + head.Forward, facing, 1));
                ResetHands();
                Move(Vec2.Zero);
                return;
            }
            if (Time.Total < contactUntil)
            {
                var center = head.position + head.Forward * 1.25f;
                for (int i = 0; i < 4; i++)
                {
                    var diagonal = head.Right * ((i & 1) == 0 ? 1 : -1) + head.Up * (i < 2 ? 1 : -1);
                    Lines.Add(center + diagonal * .012f, center + diagonal * .024f, Gold, .004f);
                }
            }
            if (state.Kind == Kind.Bow) AttackMeter(state.Attack, head);
            else if (state.Attack.Lock != "Free" || state.Attack.Result == "Range")
                Text.Add(state.Attack.Label(Environment.TickCount64), Matrix.TRS(head.position + head.Forward * 1.15f - head.Up * .18f, facing, 1));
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
        if (toggleView) return;
        if (!tracked)
        {
            ResetHands();
            pressed = true;
            Move(Vec2.Zero);
            return;
        }
        if (eye && right.IsX1JustPressed) link.Send("rapid");
        Move(Stick(left));

        rig?.Hands(left.pose, right.pose, head);
        if (eye && state.Kind == Kind.Blade)
        {
            if (stereo) DrawEnemyBars(head, link.Units, -1);
            Melee(right, head);
            pressed = right.trigger > .25f;
            return;
        }
        if (eye && state.Kind == Kind.Bow)
        {
            int locked = Archery(left, right, state, head, stereo);
            if (stereo) DrawEnemyBars(head, link.Units, locked);
            return;
        }
        if (eye && stereo) DrawEnemyBars(head, link.Units, -1);
        bow.Reset();
        bool fire = !pressed && right.trigger > .7f;
        if (right.trigger > .7f) pressed = true;
        if (right.trigger < .25f) pressed = false;
        var bar = Bar;
        if (bar.Intersect(right.aim.position, right.aim.Forward) is Vec2 pick)
        {
            var hit = bar.Point(pick);
            Lines.Add(right.aim.position, hit, Cyan, .003f);
            Lines.Add(hit - bar.Right * .014f, hit + bar.Right * .014f, Gold, .004f);
            Lines.Add(hit - bar.Up * .014f, hit + bar.Up * .014f, Gold, .004f);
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

    int Archery(Controller left, Controller right, State state, Pose head, bool stereo)
    {
        var side = new Vec3(head.Right.x, 0, head.Right.z);
        side = side.Magnitude > .01f ? side.Normalized : Vec3.Cross(look.Anchor, Vec3.Up);
        var ahead = Vec3.Cross(Vec3.Up, side);
        var shoulder = head.position + side * .21f - Vec3.Up * .13f - ahead * .07f;
        bool rapid = state.Rapid > 0;
        var l = left.pose.position;
        var r = right.pose.position;
        var delta = l - r;
        bool atShoulder = (r - shoulder).Magnitude < .24f;
        var archer = rigs[state.Hero];
        bool atString = Bow.AtString(l, left.pose.ToMatrix().Transform(archer.StringCenter), r);
        bool fire = bow.Step(right.trigger, atShoulder, delta.Magnitude, rapid, atString);
        bool drawing = bow.Phase == Phase.Draw && delta.Magnitude > .05f;
        archer.Bow(left.pose, drawing ? r : null, atString);
        if (bow.Phase == Phase.Empty && !rapid)
            Lines.Add(shoulder, shoulder - Vec3.Up * .26f, atShoulder ? Gold : new Color32(110, 74, 42, 200), .045f);
        if (bow.Phase == Phase.Arrow)
            archer.Arrow(r, right.aim.Forward);
        double flight = Time.Total - releasedAt;
        float flightDist = (float)(flight * 32.0);
        if (flight < .45 && flightDist <= arrowRange && !drawing && bow.Phase == Phase.Empty)
            archer.Arrow(arrowStart + arrowDirection * flightDist, arrowDirection);

        int lockedIndex = -1;
        if (drawing || (fire && delta.Magnitude > .05f))
        {
            var dir = delta.Normalized;
            if (drawing) archer.Arrow(r, dir);
            var units = link.Units;
            var startDota = stereo ? look.Offset(l) : Vec3.Zero;
            Vec3 rayDota;
            Vec3 hit;
            Look.TargetHit? target = null;
            if (stereo)
            {
                rayDota = look.ToDota(dir);
                target = Look.PickTarget(startDota, rayDota, units);
                float maxRangeM = units is { Reach: > 50f } ? units.Reach / Look.UnitsPerMeter : 7.5f;
                float dist = target is { } t ? Math.Max(.4f, t.DistanceMeters) : maxRangeM;
                hit = l + dir * dist;
            }
            else
            {
                FramePose? newest = capture.Posed > 0 ? capture.Frames().First().Pose : null;
                hit = look.AimPoint(newest, l, dir, head.position, Screen);
                rayDota = look.ToDota((hit - head.position).Normalized);
            }

            if (fire)
            {
                link.Send(Bow.Shot(startDota, rayDota));
                if (state.Attack.Lock == "Free" && state.Attack.Remaining(Environment.TickCount64) == 0)
                {
                    release.Play(l, .28f);
                    (arrowStart, arrowDirection, releasedAt) = (r, dir, Time.Total);
                    arrowRange = Math.Clamp((hit - r).Magnitude, 1.5f, 18f);
                    archer.Arrow(r, dir);
                }
            }
            if (drawing)
            {
                // Single clean laser continuing forward from the arrowhead tip to the exact 3D hit point or max range.
                var beamStart = l + dir * .16f;
                var back = (beamStart - hit).Normalized;
                var show = hit + back * .04f;
                var rightAxis = Vec3.Cross(back, Vec3.Up);
                rightAxis = rightAxis.Magnitude > .01f ? rightAxis.Normalized : head.Right;
                var upAxis = Vec3.Cross(rightAxis, back);
                float hitDist = (show - head.position).Magnitude;
                float mark = Math.Clamp(hitDist * .038f, .04f, .24f);

                if (target is { } hitTarget)
                {
                    lockedIndex = hitTarget.Index;
                    bool readyFire = hitTarget.InRange && bow.Primed;
                    var color = !hitTarget.InRange ? WarnRed : readyFire ? LockGreen : Cyan;
                    Lines.Add(beamStart, show, color, readyFire ? .0035f : .0024f);
                    if (hitTarget.InRange)
                    {
                        // Diamond lock reticle directly on the target in 3D space.
                        var top = show + upAxis * mark;
                        var bot = show - upAxis * mark;
                        var lt = show - rightAxis * mark;
                        var rt = show + rightAxis * mark;
                        float thick = Math.Clamp(hitDist * .005f, .005f, .022f);
                        Lines.Add(top, rt, color, thick);
                        Lines.Add(rt, bot, color, thick);
                        Lines.Add(bot, lt, color, thick);
                        Lines.Add(lt, top, color, thick);
                    }
                    else
                    {
                        // Red X marker when aiming at an enemy beyond attack range.
                        float thick = Math.Clamp(hitDist * .005f, .005f, .022f);
                        var d1 = (rightAxis + upAxis) * (mark * .85f);
                        var d2 = (rightAxis - upAxis) * (mark * .85f);
                        Lines.Add(show - d1, show + d1, WarnRed, thick);
                        Lines.Add(show - d2, show + d2, WarnRed, thick);
                        var facing = Quat.LookAt(Vec3.Zero, -head.Forward, head.Up);
                        Text.Add("OUT OF RANGE", Matrix.TRS(show + upAxis * (mark * 1.55f), facing, Math.Clamp(hitDist * .32f, .8f, 2.2f)), new Color(1f, .38f, .30f));
                    }
                }
                else
                {
                    var beamColor = bow.Primed ? new Color32(255, 215, 120, 145) : new Color32(100, 225, 220, 115);
                    Lines.Add(beamStart, show, beamColor, .002f);
                    float dot = Math.Clamp(hitDist * .018f, .025f, .10f);
                    Lines.Add(show - rightAxis * dot, show + rightAxis * dot, beamColor, .004f);
                    Lines.Add(show - upAxis * dot, show + upAxis * dot, beamColor, .004f);
                }
            }
        }
        return lockedIndex;
    }

    internal void DrawBow(Controller left, Vec3? nock) => rigs[6].Bow(left.pose, nock, false);

    // The handle runs along -Z of the grip pose, out of the top of the fist. The edge points along +Y.
    internal void DrawSword(Pose grip)
    {
        Matrix Part(float along, Vec3 size) => Matrix.TRS(grip.position + grip.Forward * along, grip.orientation, size);
        bool struck = Time.Total < contactUntil;
        steel[MatParamName.ColorTint] = struck ? new Color(.45f, 1.4f, 1.3f) : new Color(.84f, .87f, .92f);
        Mesh.Cube.Draw(brass, Part(-.11f, new Vec3(.038f, .038f, .032f)));
        Mesh.Cube.Draw(leather, Part(-.026f, new Vec3(.028f, .028f, .148f)));
        Mesh.Cube.Draw(brass, Part(Blade.Grip, new Vec3(.036f, .17f, .024f)));
        bladeMesh.Draw(steel, Matrix.TRS(grip.position + grip.Forward * Blade.Grip, grip.orientation, Vec3.One));
    }

    // Every frame of a fast swing sends the blade of the last frame and of this one, relative to
    // the eye in Dota units. The game strikes the first enemy the blade passes over within reach.
    void Melee(Controller right, Pose head)
    {
        var grip = right.pose;
        if (rig != null) rig.Sword(grip);
        else DrawSword(grip);
        var hilt = grip.position + grip.Forward * Blade.Grip;
        var tip = hilt + grip.Forward * Blade.Length;
        if (rig != null) tip = grip.ToMatrix().Transform(rig.Tip);
        float dt = Math.Max(Time.Stepf, 1f / 240);
        bool active = blade.Step(hilt, tip, dt, out var lastHilt, out var lastTip);
        if (active)
        {
            trail.Enqueue(tip);
            while (trail.Count > 7) trail.Dequeue();
            Vec3? prev = null;
            int idx = 0, count = trail.Count;
            foreach (var p in trail)
            {
                if (prev is Vec3 a)
                    Lines.Add(a, p, new Color32(90, 235, 225, (byte)(180 * idx / count)), .018f * idx / count);
                prev = p;
                idx++;
            }
        }
        else if (trail.Count > 0) trail.Clear();
        if (!active) return;
        // Only the stereo camera leans with the head.
        var lean = eye && bridge.Hooked ? look.Offset(head.position) : Vec3.Zero;
        var points = new[] { lastHilt, lastTip, hilt, tip }.Select(p => look.ToDota(p - head.position)).Append(lean);
        link.Send($"blade {blade.Id} " + string.Join(" ", points.Select(p => Invariant($"{p.x:F1} {p.y:F1} {p.z:F1}"))));
    }
}
