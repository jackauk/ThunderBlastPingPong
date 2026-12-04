using Godot;

// A jointed leg: hip, thigh, knee, shin, ankle and a shoe, posed every frame by two-bone IK
// from the hip to the ankle, with the knee bending forward over the toes. The foot stands flat
// on the ground (or lifted while it steps) and points where its owner says.
public partial class Leg : Node3D
{
    [Export] public Material Trousers;
    [Export] public Material Shoe;
    [Export] public float ThighLength = 0.43f;
    [Export] public float ShinLength = 0.41f;

    public const float AnkleHeight = 0.075f;

    // Where the joints are now (world space), for keeping things out of the leg.
    public Vector3 HipPoint { get; private set; }
    public Vector3 KneePoint { get; private set; }
    public Vector3 AnklePoint { get; private set; }
    public Vector3 Toes { get; private set; } = Vector3.Back; // the way the foot points (horizontal)

    // A white sports sock, where the leg goes into the shoe.
    static readonly StandardMaterial3D Sock = new() { AlbedoColor = new Color(0.96f, 0.96f, 0.95f), Roughness = 0.95f };

    MeshInstance3D hip;
    MeshInstance3D thigh;
    MeshInstance3D knee;
    MeshInstance3D shin;
    MeshInstance3D ankle;
    Node3D foot;

    // The buttock on this side: a rounded mass behind the hip joint, turned half way from the
    // hips' frame towards the thigh, as the real one follows the back of the thigh when the hip
    // bends (standing it sits behind the hip; in a crouch it rounds out behind, never hanging
    // under the leg). In the hips' frame: in from the joint, low and behind it, the fold where
    // the seat meets the back of the thigh.
    MeshInstance3D seat;
    Node3D hips;      // the Upper node beside the leg (the pelvis), found when first needed
    float side;       // +1 the left leg (the player's left is +X), -1 the right
    static readonly Vector3 SeatOffset = new(-0.03f, -0.02f, -0.022f);
    static readonly Vector3 SeatSize = new(0.115f, 0.125f, 0.105f); // across, down, deep (diameters)

    public override void _Ready()
    {
        TopLevel = true;
        // The thigh as an adult's (circumference about 56 cm at the top, 50 at the middle, 38
        // above the knee): full and round high up, tapering to the knee.
        hip = Limb.Joint(this, 0.086f, Trousers);
        thigh = Limb.Profiled(this, new[] { (0f, 0.086f), (0.15f, 0.089f), (0.45f, 0.08f), (0.75f, 0.067f), (0.92f, 0.059f), (1f, 0.057f) }, Trousers);
        knee = Limb.Joint(this, 0.059f, Trousers);
        shin = Limb.Bone(this, 0.055f, 0.042f, Trousers);
        ankle = Limb.Joint(this, 0.036f, Sock);
        side = Name.ToString().Contains("Left") ? 1f : -1f;
        seat = Limb.Ellipsoid(this, Vector3.Zero, Vector3.One, Trousers, smooth: true);

        // The shoe (ShoeShape: in foot space, +Z towards the toes, origin under the ankle on the
        // ground), the left or right one by the leg's name; its upper in the Shoe material.
        foot = new Node3D();
        AddChild(foot);
        var shoe = new MeshInstance3D { Mesh = ShoeShape.For(Name.ToString().Contains("Left")) };
        if (Shoe != null)
            shoe.SetSurfaceOverrideMaterial(0, Shoe);
        foot.AddChild(shoe);
    }

    // hipPos: the hip joint; footPos: the ground point under the ankle (higher while stepping);
    // toes: horizontal direction the foot points. The knee bends towards the toes, or towards
    // kneeToward when given (a knee turned out or in).
    public void Solve(Vector3 hipPos, Vector3 footPos, Vector3 toes, Vector3 kneeToward = default)
    {
        toes = new Vector3(toes.X, 0f, toes.Z).Normalized();
        // The leg keeps its length: out of reach, the foot comes up short of its place (lifted).
        Vector3 anklePos = Limb.Reach(hipPos, footPos + Vector3.Up * AnkleHeight, ThighLength, ShinLength);
        footPos = anklePos - Vector3.Up * AnkleHeight;
        Vector3 kneePos = Limb.TwoBone(hipPos, anklePos, ThighLength, ShinLength, kneeToward == default ? toes : kneeToward);

        hip.GlobalPosition = hipPos;
        HipPoint = hipPos;
        KneePoint = kneePos;
        AnklePoint = anklePos;
        Limb.PlaceBone(thigh, hipPos, kneePos);
        knee.GlobalPosition = kneePos;
        Limb.PlaceBone(shin, kneePos, anklePos);
        ankle.GlobalPosition = anklePos;
        foot.GlobalTransform = new Transform3D(new Basis(Vector3.Up.Cross(toes), Vector3.Up, toes), footPos);
        Toes = toes;
        PlaceSeat(hipPos, kneePos, toes);
    }

    void PlaceSeat(Vector3 hipPos, Vector3 kneePos, Vector3 toes)
    {
        hips ??= GetParent()?.GetNodeOrNull<Node3D>("Upper");
        // The hips' frame (or, without one, upright facing the toes).
        Basis frame = hips != null ? hips.GlobalBasis.Orthonormalized() : new Basis(Vector3.Up.Cross(toes), Vector3.Up, toes);
        Vector3 down = -frame.Y, thighWay = (kneePos - hipPos).Normalized();
        Basis half = frame;
        if (down.Dot(thighWay) > -0.999f)
            half = new Basis(Quaternion.Identity.Slerp(new Quaternion(down, thighWay), 0.5f)) * frame;
        Vector3 at = hipPos + half * new Vector3(side * SeatOffset.X, SeatOffset.Y, SeatOffset.Z);
        seat.GlobalTransform = new Transform3D(half * Basis.FromScale(SeatSize), at);
    }
}
