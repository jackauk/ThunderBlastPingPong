using Godot;
using System.Collections.Generic;

// A table tennis court shoe, built once for each foot and shared by every leg. Foot space as
// Leg has it: +Z towards the toes, +Y up, +X the foot's left; the origin on the ground under the
// ankle, which sits over the back third of the shoe (the heel 8.5 cm behind it, the toe 19 cm
// ahead, as PoseCheck and the Pose Lab measure the foot).
//
// The shape follows a shoe last: a rounded heel, a narrow waist, the widest part across the ball
// of the foot, and a rounded toe box; the inner side (the big toe's) runs straighter and fuller
// than the outer, so a left and a right shoe are mirror images, not the same. The parts:
//  - outsole: gum rubber, thin and flat as court shoes have it, the toe turned up a little;
//  - midsole: a light band of foam above it, a few millimetres wider than the upper;
//  - upper (surface 0, the leg's Shoe material): mesh and leather over the last, with
//    overlays (toe cap, heel counter, the mudguard round the bottom edge), a stripe down each
//    side, and the collar's opening, lined dark, where the leg comes out, ringed with padding;
//  - tongue, eyelet stays and criss-cross laces over the instep.
public static class ShoeShape
{
    // Lengthwise: heel to toe (metres, foot space).
    const float HeelZ = -0.085f, ToeZ = 0.19f, Length = ToeZ - HeelZ;
    const float OutsoleTop = 0.009f, MidsoleTop = 0.026f;
    const float Squareness = 2.4f;   // the upper's cross-section: 2 an ellipse, more is boxier
    const int Along = 64, Around = 36;

    public enum Part { Upper, Overlay, Stripe, Lining, Midsole, Outsole, Laces }

    static readonly Dictionary<Part, Color> Colours = new()
    {
        [Part.Overlay] = new Color(0.72f, 0.74f, 0.78f),
        [Part.Stripe] = new Color(0.1f, 0.22f, 0.55f),
        [Part.Lining] = new Color(0.08f, 0.08f, 0.1f),
        [Part.Midsole] = new Color(0.95f, 0.95f, 0.93f),
        [Part.Outsole] = new Color(0.62f, 0.4f, 0.2f),   // gum rubber
        [Part.Laces] = new Color(0.82f, 0.84f, 0.88f),
    };

    static ArrayMesh left, right;

    // The shoe for the left or right foot. Surface 0 is the upper: give it the leg's material.
    public static ArrayMesh For(bool leftFoot) => leftFoot ? left ??= Build(true) : right ??= Build(false);

    // ---------------------------------------------------------------- the last

    static float T(float z) => (z - HeelZ) / Length;

    // The toe turned up off the floor, as a shoe's toe spring.
    static float Spring(float z) => 0.011f * Mathf.SmoothStep(0.12f, ToeZ, z);

    static float Smooth(float t, (float T, float V)[] keys)
    {
        if (t <= keys[0].T)
            return keys[0].V;
        for (int i = 1; i < keys.Length; i++)
            if (t <= keys[i].T)
                return Mathf.Lerp(keys[i - 1].V, keys[i].V, Mathf.SmoothStep(0f, 1f, (t - keys[i - 1].T) / (keys[i].T - keys[i - 1].T)));
        return keys[^1].V;
    }

    // Rounding at the ends: the heel's curve over its last 12 %, the toe's over its last 16 %.
    static float Ends(float t) =>
        Mathf.Sqrt(Mathf.Max(1f - Mathf.Pow(Mathf.Max(0.12f - t, 0f) / 0.12f, 2f), 0f))
        * Mathf.Sqrt(Mathf.Max(1f - Mathf.Pow(Mathf.Max(t - 0.84f, 0f) / 0.16f, 2f), 0f));

    // Half the width on the inner (big toe) side and on the outer side.
    static float InnerHalf(float t) => Smooth(t, new[] { (0.1f, 0.031f), (0.42f, 0.036f), (0.7f, 0.052f), (0.84f, 0.047f) }) * Ends(t);
    static float OuterHalf(float t) => Smooth(t, new[] { (0.1f, 0.031f), (0.45f, 0.03f), (0.7f, 0.046f), (0.84f, 0.04f) }) * Ends(t);

    // The upper's height above the midsole: up the heel counter, down at the ankle notch, up over
    // the instep, down to the toe box.
    static float Height(float t) =>
        Smooth(t, new[] { (0f, 0.052f), (0.07f, 0.064f), (0.28f, 0.054f), (0.46f, 0.07f), (0.62f, 0.063f), (0.8f, 0.042f), (0.92f, 0.033f), (1f, 0.02f) })
        * Mathf.Lerp(1f, Ends(t), 0.55f);

    // The upper at (t along, a round from the +X side's bottom over the top to the -X side's).
    static Vector3 UpperPoint(bool leftFoot, float t, float a)
    {
        float z = HeelZ + t * Length;
        float c = Mathf.Cos(a), s = Mathf.Sin(a);
        // The inner side is -X on a left foot, +X on a right one.
        bool plusIsInner = !leftFoot;
        float half = (c >= 0f) == plusIsInner ? InnerHalf(t) : OuterHalf(t);
        float x = Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), 2f / Squareness) * half;
        float y = MidsoleTop + Spring(z) + Height(t) * Mathf.Pow(Mathf.Abs(s), 2f / Squareness);
        return new Vector3(x, y, z);
    }

    // The top of the upper over (x, z), for laying things on it.
    static float TopAt(bool leftFoot, float x, float z)
    {
        float t = Mathf.Clamp(T(z), 0f, 1f);
        bool plusIsInner = !leftFoot;
        float half = Mathf.Max((x >= 0f) == plusIsInner ? InnerHalf(t) : OuterHalf(t), 1e-4f);
        float c = Mathf.Pow(Mathf.Clamp(Mathf.Abs(x) / half, 0f, 1f), Squareness / 2f);
        float s = Mathf.Sqrt(Mathf.Max(1f - c * c, 0f));
        return MidsoleTop + Spring(z) + Height(t) * Mathf.Pow(s, 2f / Squareness);
    }

    // The collar's opening (seen from above): an ellipse over the back of the shoe, short of the
    // heel's edge.
    const float CollarZ = -0.012f, CollarHalfX = 0.026f, CollarHalfZ = 0.041f;

    // The upper's normal at (t, a), outwards.
    static Vector3 UpperNormal(bool leftFoot, float t, float a)
    {
        const float e = 0.002f;
        Vector3 dt = UpperPoint(leftFoot, Mathf.Min(t + e, 1f), a) - UpperPoint(leftFoot, Mathf.Max(t - e, 0f), a);
        Vector3 da = UpperPoint(leftFoot, t, a + e) - UpperPoint(leftFoot, t, a - e);
        // The steps are fractions of a millimetre: made unit first, so their cross is not lost.
        Vector3 n = da.LengthSquared() > 1e-14f && dt.LengthSquared() > 1e-14f ? da.Normalized().Cross(dt.Normalized()) : Vector3.Zero;
        if (n.LengthSquared() < 1e-8f)
            n = t < 0.5f ? Vector3.Forward : Vector3.Back; // the very tip of the heel or toe
        return n.Normalized();
    }

    // The angle round the upper at this height fraction, on the +X side or the -X one.
    static float AngleAt(float fraction, bool plusSide)
    {
        float a = Mathf.Asin(Mathf.Clamp(Mathf.Pow(Mathf.Clamp(fraction, 0f, 1f), Squareness / 2f), 0f, 1f));
        return plusSide ? a : Mathf.Pi - a;
    }

    // A piece laid over the upper this far out: from t0 to t1 along, between two height
    // fractions (each a function of t) on both sides, so its edges are smooth curves.
    static void Overlay(SurfaceTool st, bool leftFoot, float t0, float t1, System.Func<float, float> low, System.Func<float, float> high, float lift)
    {
        const int steps = 48, rows = 10;
        foreach (bool plusSide in new[] { true, false })
        {
            for (int i = 0; i < steps; i++)
            {
                float ta = Mathf.Lerp(t0, t1, (float)i / steps), tb = Mathf.Lerp(t0, t1, (float)(i + 1) / steps);
                for (int k = 0; k < rows; k++)
                {
                    (Vector3, Vector3) P(float t, int row)
                    {
                        float lo = low(t), hi = Mathf.Max(high(t), lo);
                        float a = AngleAt(Mathf.Lerp(lo, hi, (float)row / rows), plusSide);
                        Vector3 n = UpperNormal(leftFoot, t, a);
                        return (UpperPoint(leftFoot, t, a) + n * lift, n);
                    }
                    Quad(st, P(ta, k), P(tb, k), P(tb, k + 1), P(ta, k + 1));
                }
            }
        }
    }

    // ---------------------------------------------------------------- building

    static ArrayMesh Build(bool leftFoot)
    {
        var tools = new Dictionary<Part, SurfaceTool>();
        SurfaceTool Tool(Part part)
        {
            if (!tools.TryGetValue(part, out SurfaceTool st))
            {
                st = new SurfaceTool();
                st.Begin(Mesh.PrimitiveType.Triangles);
                tools[part] = st;
            }
            return st;
        }

        // The upper: a grid over (t, a), normals from the surface itself.
        Vector3 Normal(float t, float a) => UpperNormal(leftFoot, t, a);
        for (int i = 0; i < Along; i++)
        {
            float t0 = (float)i / Along, t1 = (float)(i + 1) / Along;
            for (int k = 0; k < Around; k++)
            {
                float a0 = Mathf.Pi * k / Around, a1 = Mathf.Pi * (k + 1) / Around;
                Quad(Tool(Part.Upper), (UpperPoint(leftFoot, t0, a0), Normal(t0, a0)), (UpperPoint(leftFoot, t1, a0), Normal(t1, a0)),
                     (UpperPoint(leftFoot, t1, a1), Normal(t1, a1)), (UpperPoint(leftFoot, t0, a1), Normal(t0, a1)));
            }
        }

        // The overlays, laid over it: the mudguard round the bottom edge, the toe cap rising to
        // cover the toe, the heel counter, and a stripe down each side slanting up to the heel.
        SurfaceTool overlay = Tool(Part.Overlay);
        Overlay(overlay, leftFoot, 0f, 1f, _ => 0f, _ => 0.15f, 0.0007f);
        Overlay(overlay, leftFoot, 0.74f, 1f, _ => 0.1f, t => Mathf.Lerp(0.42f, 1f, Mathf.SmoothStep(0.76f, 0.93f, t)), 0.0009f);
        Overlay(overlay, leftFoot, 0f, 0.17f, _ => 0.1f, t => Mathf.Lerp(0.82f, 0.4f, Mathf.SmoothStep(0.08f, 0.17f, t)), 0.0009f);
        static float Line(float t) => 0.26f + 1.0f * (0.7f - t);
        Overlay(Tool(Part.Stripe), leftFoot, 0.24f, 0.7f, t => Mathf.Max(Line(t) - 0.065f, 0.17f), t => Mathf.Min(Line(t) + 0.065f, 0.84f), 0.0014f);

        // The collar's opening, lined dark: an elliptical patch on the top, where the leg comes out.
        for (int r = 0; r < 6; r++)
            for (int k = 0; k < 32; k++)
            {
                (Vector3, Vector3) L(int rr, int kk)
                {
                    float rad = rr / 6f, phi = Mathf.Tau * kk / 32f;
                    float x = CollarHalfX * rad * Mathf.Cos(phi), z = CollarZ + CollarHalfZ * rad * Mathf.Sin(phi);
                    return (new Vector3(x, TopAt(leftFoot, x, z) + 0.0012f, z), Vector3.Up);
                }
                Quad(Tool(Part.Lining), L(r, k), L(r + 1, k), L(r + 1, k + 1), L(r, k + 1));
            }

        // The sole: midsole and outsole, each the last's outline a little wider, from one height
        // to another (the toe spring lifting both).
        Vector2[] outline = Outline(leftFoot, 0.004f);
        Slab(Tool(Part.Midsole), outline, OutsoleTop, MidsoleTop + 0.001f);
        Slab(Tool(Part.Outsole), Outline(leftFoot, 0.0035f), 0f, OutsoleTop);

        // The collar's padding round the opening.
        Tube(Tool(Part.Overlay), phi =>
        {
            float x = CollarHalfX * Mathf.Cos(phi), z = CollarZ + CollarHalfZ * Mathf.Sin(phi);
            return new Vector3(x, TopAt(leftFoot, x, z) + 0.002f, z);
        }, 0.006f, 40, true);

        // The tongue: a padded strip up the instep, from the collar's front to the laces' end.
        float tongueFrom = CollarZ + CollarHalfZ * 0.6f, tongueTo = 0.105f;
        for (int i = 0; i < 16; i++)
        {
            float z0 = Mathf.Lerp(tongueFrom, tongueTo, i / 16f), z1 = Mathf.Lerp(tongueFrom, tongueTo, (i + 1) / 16f);
            for (int k = 0; k < 6; k++)
            {
                float x0 = Mathf.Lerp(-0.017f, 0.017f, k / 6f), x1 = Mathf.Lerp(-0.017f, 0.017f, (k + 1) / 6f);
                Vector3 P(float x, float z) => new(x, TopAt(leftFoot, x, z) + 0.004f * (1f - Mathf.Pow(x / 0.017f, 2f)) + 0.0015f, z);
                Quad(Tool(Part.Upper), (P(x0, z0), Vector3.Up), (P(x0, z1), Vector3.Up), (P(x1, z1), Vector3.Up), (P(x1, z0), Vector3.Up));
            }
        }

        // The eyelet stays either side of the tongue, and the laces crossing between them.
        foreach (float side in new[] { -1f, 1f })
            Tube(Tool(Part.Overlay), u =>
            {
                float z = Mathf.Lerp(tongueFrom + 0.004f, tongueTo - 0.006f, u / Mathf.Tau);
                float x = side * 0.021f;
                return new Vector3(x, TopAt(leftFoot, x, z) + 0.001f, z);
            }, 0.0035f, 12, false);
        const int Rows = 6;
        for (int r = 0; r < Rows; r++)
        {
            float zA = Mathf.Lerp(tongueFrom + 0.008f, tongueTo - 0.01f, r / (float)(Rows - 1));
            float zB = Mathf.Lerp(tongueFrom + 0.008f, tongueTo - 0.01f, Mathf.Min(r + 1, Rows - 1) / (float)(Rows - 1));
            foreach (var (from, to) in new[] { ((-0.02f, zA), (0.02f, zB)), ((0.02f, zA), (-0.02f, zB)) })
            {
                if (r == Rows - 1 && from.Item2 != to.Item2)
                    continue;
                Vector3 a = new(from.Item1, 0f, from.Item2), b = new(to.Item1, 0f, r == Rows - 1 ? from.Item2 : to.Item2);
                Tube(Tool(Part.Laces), u =>
                {
                    Vector3 p = a.Lerp(b, u / Mathf.Tau);
                    p.Y = TopAt(leftFoot, p.X, p.Z) + 0.0075f;
                    return p;
                }, 0.0016f, 8, false);
            }
        }

        var mesh = new ArrayMesh();
        foreach (Part part in System.Enum.GetValues<Part>())
        {
            if (!tools.TryGetValue(part, out SurfaceTool st))
                continue;
            st.Commit(mesh);
            if (part != Part.Upper)
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, Material(part));
        }
        return mesh;
    }

    static readonly Dictionary<Part, StandardMaterial3D> materials = new();
    static StandardMaterial3D Material(Part part)
    {
        if (!materials.TryGetValue(part, out StandardMaterial3D m))
        {
            m = new StandardMaterial3D
            {
                AlbedoColor = Colours[part],
                Roughness = part switch { Part.Outsole => 0.85f, Part.Laces => 0.9f, Part.Lining => 0.95f, Part.Stripe => 0.45f, _ => 0.6f },
            };
            materials[part] = m;
        }
        return m;
    }

    // The last's outline seen from below (x, z), grown by margin, heel to toe on one side and back.
    static Vector2[] Outline(bool leftFoot, float margin)
    {
        const int n = 48;
        var plus = new List<Vector2>();
        var minus = new List<Vector2>();
        bool plusIsInner = !leftFoot;
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n;
            float z = HeelZ + t * Length;
            float wp = (plusIsInner ? InnerHalf(t) : OuterHalf(t)), wm = (plusIsInner ? OuterHalf(t) : InnerHalf(t));
            // The margin round the ends too: the heel and toe pushed out with the sides.
            float zOut = z + (i == 0 ? -margin : i == n ? margin : 0f);
            plus.Add(new Vector2(wp + margin * Ends(t), zOut));
            minus.Add(new Vector2(-(wm + margin * Ends(t)), zOut));
        }
        var outline = new List<Vector2>(plus);
        for (int i = minus.Count - 2; i >= 1; i--)
            outline.Add(minus[i]);
        return outline.ToArray();
    }

    // A flat slab of this outline from y0 to y1 (both lifted by the toe spring), its edge rounded
    // by smooth normals.
    static void Slab(SurfaceTool st, Vector2[] outline, float y0, float y1)
    {
        Vector3 At(Vector2 p, float y) => new(p.X, y + Spring(p.Y), p.Y);
        int[] tris = Geometry2D.TriangulatePolygon(outline);
        for (int i = 0; i < tris.Length; i += 3)
        {
            Vector2 a = outline[tris[i]], b = outline[tris[i + 1]], c = outline[tris[i + 2]];
            Tri(st, (At(a, y1), Vector3.Up), (At(c, y1), Vector3.Up), (At(b, y1), Vector3.Up));
            Tri(st, (At(a, y0), Vector3.Down), (At(b, y0), Vector3.Down), (At(c, y0), Vector3.Down));
        }
        int n = outline.Length;
        float winding = 0f;
        for (int i = 0; i < n; i++)
            winding += outline[i].X * outline[(i + 1) % n].Y - outline[(i + 1) % n].X * outline[i].Y;
        float sign = winding > 0f ? 1f : -1f;
        Vector3 EdgeNormal(int i)
        {
            Vector2 d = outline[(i + 1) % n] - outline[(i + n - 1) % n];
            return new Vector3(d.Y * sign, 0f, -d.X * sign).Normalized();
        }
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            Quad(st, (At(outline[i], y0), EdgeNormal(i)), (At(outline[j], y0), EdgeNormal(j)),
                     (At(outline[j], y1), EdgeNormal(j)), (At(outline[i], y1), EdgeNormal(i)));
        }
    }

    // A round tube of this radius along a path (u from 0 to 2 pi), closed into a loop or open.
    static void Tube(SurfaceTool st, System.Func<float, Vector3> path, float radius, int steps, bool loop)
    {
        const int sides = 8;
        var rings = new List<(Vector3 P, Vector3 Side, Vector3 Up)>();
        for (int i = 0; i <= steps; i++)
        {
            float u = Mathf.Tau * i / steps;
            Vector3 p = path(u);
            Vector3 tangent = (path(u + 0.01f) - path(u - 0.01f)).Normalized();
            Vector3 side = tangent.Cross(Vector3.Up);
            if (side.LengthSquared() < 1e-6f)
                side = Vector3.Right;
            side = side.Normalized();
            rings.Add((p, side, side.Cross(tangent).Normalized()));
        }
        for (int i = 0; i < steps; i++)
        {
            for (int k = 0; k < sides; k++)
            {
                float b0 = Mathf.Tau * k / sides, b1 = Mathf.Tau * (k + 1) / sides;
                Vector3 N(int r, float b) => (rings[r].Side * Mathf.Cos(b) + rings[r].Up * Mathf.Sin(b)).Normalized();
                Quad(st, (rings[i].P + N(i, b0) * radius, N(i, b0)), (rings[i + 1].P + N(i + 1, b0) * radius, N(i + 1, b0)),
                         (rings[i + 1].P + N(i + 1, b1) * radius, N(i + 1, b1)), (rings[i].P + N(i, b1) * radius, N(i, b1)));
            }
        }
    }

    // A triangle wound to face the way its normals point (Godot's front faces wind clockwise), so
    // the callers need not mind the order of the corners.
    static void Tri(SurfaceTool st, (Vector3 P, Vector3 N) a, (Vector3 P, Vector3 N) b, (Vector3 P, Vector3 N) c)
    {
        Vector3 facing = (b.P - a.P).Cross(c.P - a.P);
        if (facing.Dot(a.N + b.N + c.N) > 0f)
            (b, c) = (c, b); // Godot's front faces wind clockwise
        foreach (var (p, n) in new[] { a, b, c })
        {
            st.SetNormal(n);
            st.AddVertex(p);
        }
    }

    static void Quad(SurfaceTool st, (Vector3, Vector3) a, (Vector3, Vector3) b, (Vector3, Vector3) c, (Vector3, Vector3) d)
    {
        Tri(st, a, b, c);
        Tri(st, a, c, d);
    }
}
