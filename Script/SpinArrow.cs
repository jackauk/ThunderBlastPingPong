using Godot;
using System.Collections.Generic;

// A curved arrow round the ball showing how it spins: it lies across the spin axis and points the
// way the ball turns (right-hand rule), orange for topspin and blue for backspin like the ball's
// glow, with the kind of spin and its rate written above. It follows the ball and its current
// spin (which a bounce changes), turning slowly the same way so the direction reads at a glance.
// Drawn over everything so the table or the net never hide it. The match shows it during the
// slow-motion serve, from the moment the ball leaves the blade.
public partial class SpinArrow : Node3D
{
    const float ArcRadius = 0.065f;
    const float TubeRadius = 0.0045f;
    const float ArcDegrees = 280f;
    const float HeadLength = 0.032f;
    const float HeadRadius = 0.013f;
    const int ArcSegments = 40;
    const int TubeSides = 8;
    const float MinSpin = 5f;            // rad/s: less than this is shown as no spin
    const float TurnsPerSecond = 0.8f;   // real time, whatever the slow motion

    static readonly Color TopspinColor = new(1f, 0.5f, 0.12f);
    static readonly Color BackspinColor = new(0.25f, 0.65f, 1f);

    Ball ball;
    Node3D arrow;
    MeshInstance3D mesh;
    StandardMaterial3D material;
    Label3D label;
    float turn;

    public override void _Ready()
    {
        arrow = new Node3D();
        AddChild(arrow);
        material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            VertexColorUseAsAlbedo = true,
            NoDepthTest = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            RenderPriority = 10
        };
        mesh = new MeshInstance3D { Mesh = BuildMesh(), MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        arrow.AddChild(mesh);

        label = new Label3D
        {
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FixedSize = true,
            PixelSize = 0.0009f,
            FontSize = 22,
            OutlineSize = 6,
            OutlineModulate = new Color(0f, 0f, 0f, 0.85f),
            RenderPriority = 11,
            OutlineRenderPriority = 10
        };
        AddChild(label);
        Visible = false;
    }

    public void Attach(Ball target)
    {
        ball = target;
        turn = 0f;
        Visible = true;
        Follow(0f);
    }

    public void Detach()
    {
        ball = null;
        Visible = false;
    }

    public override void _Process(double delta)
    {
        if (ball == null)
            return;
        Follow((float)(delta / Mathf.Max(Engine.TimeScale, 1e-3)));
    }

    void Follow(float realDt)
    {
        GlobalPosition = ball.GlobalPosition;
        BallState s = ball.State;
        float rate = s.Spin.Length();
        arrow.Visible = rate >= MinSpin;
        if (!arrow.Visible)
        {
            label.Text = "no spin";
            label.Modulate = Colors.White;
            label.Position = new Vector3(0f, ArcRadius + 0.03f, 0f);
            return;
        }

        // The arc is built round local +Y; that is the spin axis, the arrow pointing the way a
        // positive turn about it goes.
        Vector3 axis = s.Spin / rate;
        Vector3 side = Mathf.Abs(axis.Dot(Vector3.Up)) < 0.95f ? axis.Cross(Vector3.Up) : axis.Cross(Vector3.Right);
        side = side.Normalized();
        var frame = new Basis(side, axis, side.Cross(axis));
        turn = Mathf.Wrap(turn + realDt * TurnsPerSecond * Mathf.Tau, 0f, Mathf.Tau);
        arrow.Basis = frame * new Basis(Vector3.Up, turn);

        // Topspin turns the ball's top towards its direction of travel (as Ball's glow).
        bool topspin = s.Spin.X * s.Velocity.Z >= 0f;
        Color color = topspin ? TopspinColor : BackspinColor;
        material.AlbedoColor = color;
        label.Text = $"{Describe(s)}  {rate * 60f / Mathf.Tau:F0} rpm";
        label.Modulate = color.Lightened(0.35f);
        label.Position = new Vector3(0f, ArcRadius + 0.03f, 0f);
    }

    // "topspin", "backspin + sidespin", "sidespin"...: the parts that make up a good share of it.
    static string Describe(BallState s)
    {
        float top = s.Spin.X * Mathf.Sign(s.Velocity.Z == 0f ? 1f : s.Velocity.Z);
        float side = s.Spin.Y;
        float rate = s.Spin.Length();
        var parts = new List<string>();
        if (Mathf.Abs(top) >= 0.3f * rate)
            parts.Add(top >= 0f ? "topspin" : "backspin");
        if (Mathf.Abs(side) >= 0.3f * rate)
            parts.Add("sidespin");
        if (parts.Count == 0)
            parts.Add("corkscrew spin");
        return string.Join(" + ", parts);
    }

    // A tube along most of a circle in the local XZ plane round +Y, fading in from its tail, and a
    // cone at its head pointing the way a positive turn about +Y goes (X towards -Z). White, so
    // the instance's colour tints it.
    static ArrayMesh BuildMesh()
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        float arc = Mathf.DegToRad(ArcDegrees);
        Vector3 At(float a) => new(ArcRadius * Mathf.Cos(a), 0f, -ArcRadius * Mathf.Sin(a));
        Vector3 Tangent(float a) => new(-Mathf.Sin(a), 0f, -Mathf.Cos(a));

        // The tube, its rings round the arc.
        var rings = new List<Vector3[]>();
        var alphas = new List<float>();
        for (int i = 0; i <= ArcSegments; i++)
        {
            float a = arc * i / ArcSegments;
            Vector3 centre = At(a), outward = centre.Normalized();
            var ring = new Vector3[TubeSides];
            for (int k = 0; k < TubeSides; k++)
            {
                float b = Mathf.Tau * k / TubeSides;
                ring[k] = centre + (outward * Mathf.Cos(b) + Vector3.Up * Mathf.Sin(b)) * TubeRadius;
            }
            rings.Add(ring);
            alphas.Add(Mathf.Lerp(0.15f, 1f, Mathf.SmoothStep(0f, 0.6f, (float)i / ArcSegments)));
        }
        for (int i = 0; i < ArcSegments; i++)
        {
            for (int k = 0; k < TubeSides; k++)
            {
                int n = (k + 1) % TubeSides;
                Color c0 = new(1f, 1f, 1f, alphas[i]), c1 = new(1f, 1f, 1f, alphas[i + 1]);
                Tri(st, rings[i][k], c0, rings[i + 1][k], c1, rings[i + 1][n], c1);
                Tri(st, rings[i][k], c0, rings[i + 1][n], c1, rings[i][n], c0);
            }
        }

        // The head: a cone from the arc's end along its tangent.
        Vector3 baseCentre = At(arc), dir = Tangent(arc), tip = baseCentre + dir * HeadLength;
        Vector3 u = baseCentre.Normalized(), w = Vector3.Up;
        Color solid = Colors.White;
        for (int k = 0; k < 16; k++)
        {
            float b0 = Mathf.Tau * k / 16, b1 = Mathf.Tau * (k + 1) / 16;
            Vector3 p0 = baseCentre + (u * Mathf.Cos(b0) + w * Mathf.Sin(b0)) * HeadRadius;
            Vector3 p1 = baseCentre + (u * Mathf.Cos(b1) + w * Mathf.Sin(b1)) * HeadRadius;
            Tri(st, p0, solid, p1, solid, tip, solid);
            Tri(st, p1, solid, p0, solid, baseCentre, solid);
        }
        return st.Commit();
    }

    static void Tri(SurfaceTool st, Vector3 a, Color ca, Vector3 b, Color cb, Vector3 c, Color cc)
    {
        st.SetColor(ca); st.AddVertex(a);
        st.SetColor(cb); st.AddVertex(b);
        st.SetColor(cc); st.AddVertex(c);
    }
}
