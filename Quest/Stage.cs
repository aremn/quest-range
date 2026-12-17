using StereoKit;
using static System.FormattableString;

namespace QuestRange;

sealed class Stage
{
    readonly Workshop link;
    readonly Material material = Material.Unlit.Copy();
    readonly Bow bow = new();
    readonly float aspect;
    Panel panel;
    double moveAt;
    bool moving, pressed, turning;
    static readonly Color32 Gold = new(255, 190, 77, 255);
    static readonly Color32 Cyan = new(66, 243, 222, 255);

    public Stage(Tex texture, Workshop link)
    {
        this.link = link;
        aspect = (float)texture.Width / texture.Height;
        material[MatParamName.DiffuseTex] = texture;
        Renderer.EnableSky = false;
        Renderer.ClearColor = new Color(.006f, .012f, .025f);
        Input.HandVisible(Handed.Left, true);
        Input.HandVisible(Handed.Right, true);
    }

    void Recenter()
    {
        var head = Input.Head;
        var forward = new Vec3(head.Forward.x, 0, head.Forward.z);
        if (forward.Magnitude < .1f) return;
        forward = forward.Normalized;
        panel = new Panel(head.position + forward * 1.8f - Vec3.Up * .12f,
            Vec3.Cross(forward, Vec3.Up), forward, 3.1f, 3.1f / aspect);
        bow.Reset();
    }

    void StopMoving()
    {
        if (moving) link.Send("stop");
        moving = false;
    }

    public void Draw(State state)
    {
        var right = Input.Controller(Handed.Right);
        var left = Input.Controller(Handed.Left);
        if (panel.Width == 0 || left.IsX2JustPressed) Recenter();
        if (panel.Width == 0) return;
        var face = Quat.LookDir(-panel.Forward);
        Mesh.Quad.Draw(material, Matrix.TRS(panel.Center, face, new Vec3(panel.Width, panel.Height, 1)));
        bool tracked = right.IsTracked && left.IsTracked;
        string status = !tracked ? "TRACKING LOST" : !state.Eye ? "TACTICAL    /    RT  ORDER        B  VIEW"
            : state.Rapid > 0 ? $"RAPID   {state.Rapid}s    /    DRAW AT BOW"
            : $"{bow.Phase.ToString().ToUpperInvariant()}    /    {(state.Cooldown > 0 ? $"COOLDOWN   {state.Cooldown}s" : "A  RAPID")}";
        Text.Add(status, Matrix.TRS(panel.Center + Vec3.Up * (panel.Height / 2 + .07f), face, 2.1f));
        if (!tracked)
        {
            bow.Reset();
            pressed = true;
            StopMoving();
            return;
        }
        if (right.IsX2JustPressed) link.Send("view");
        if (state.Eye && right.IsX1JustPressed) link.Send("rapid");
        if (state.Eye && !turning && Math.Abs(right.stick.x) > .7f)
        {
            link.Send(right.stick.x > 0 ? "turn 1" : "turn -1");
            turning = true;
        }
        if (Math.Abs(right.stick.x) < .3f) turning = false;
        if (left.stick.Magnitude > .2f)
        {
            if (Time.Total >= moveAt)
            {
                var dir = left.stick.Normalized;
                link.Send(Invariant($"move {dir.x:F4} {dir.y:F4}"));
                moving = true;
                moveAt = Time.Total + .09;
            }
        }
        else StopMoving();

        var l = left.pose.position;
        var r = right.pose.position;
        bool fire;
        Vec2? aim;
        if (state.Eye)
        {
            var shoulder = Input.Head.position + panel.Right * .21f - Vec3.Up * .13f - panel.Forward * .07f;
            var color = state.Rapid > 0 ? Gold : Cyan;
            Lines.Add(shoulder, shoulder - Vec3.Up * .28f, color, .055f);
            var delta = l - r;
            fire = bow.Step(right.trigger, (r - shoulder).Magnitude < .24f, delta.Magnitude, state.Rapid > 0);
            var up = left.pose.Up * .38f;
            var tip = l - left.aim.Forward * .08f;
            Lines.Add(l, tip + up, color, .019f);
            Lines.Add(l, tip - up, color, .019f);
            var stringPos = bow.Phase == Phase.Draw ? r : tip;
            Lines.Add(tip + up, stringPos, Gold, .003f);
            Lines.Add(tip - up, stringPos, Gold, .003f);
            if (bow.Phase == Phase.Arrow) Lines.Add(r, r + right.aim.Forward * .35f, Gold, .007f);
            if (bow.Phase == Phase.Draw) Lines.Add(r, l, Gold, .007f);
            aim = (fire || bow.Phase == Phase.Draw) ? panel.Intersect(l, delta) : null;
        }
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
            Lines.Add(point - Vec3.Up * .019f, point + Vec3.Up * .019f, Gold, .004f);
            if (fire) link.Send(Invariant($"{(state.Eye ? "shot" : "click")} {uv.x:F5} {uv.y:F5}"));
        }
    }
}
