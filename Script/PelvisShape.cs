using Godot;

// The hips as one smooth shape (in the Upper node's space: origin between the hip joints, +Y up,
// +Z forward, the legs joining at x = ±HipHalfWidth), for the shorts: the pelvis round the
// waist, the top of the seat behind, and below them the tops of the thighs, all blended softly
// into each other, without the lumps of a capsule, the hip joints' balls and the thighs meeting.
// Its lower lobes taper in just inside the thighs' tops (Leg), which carry on from them as they
// swing; the top reaches up inside the shirt. The buttocks themselves go with the legs (Leg's
// seat), so they follow the thighs as the hips bend instead of hanging under them in a crouch.
//
// Built once from a smooth union of simple shapes (ellipsoids and the thighs' round tops),
// measured round each height from the middle, and shared.
public static class PelvisShape
{
    const float HipHalfWidth = 0.1f;
    const float Bottom = -0.07f, Top = 0.3f;
    const int Heights = 44, Around = 72;
    const float Blend = 0.045f; // how softly the shapes run into each other (metres)

    static ArrayMesh mesh;
    public static ArrayMesh Mesh => mesh ??= Build();

    // Distance-like field: negative inside. Each part an ellipsoid's scaled distance.
    static float Ellipsoid(Vector3 p, Vector3 centre, Vector3 radii)
    {
        Vector3 q = (p - centre) / radii;
        float k = q.Length();
        return (k - 1f) * Mathf.Min(radii.X, Mathf.Min(radii.Y, radii.Z));
    }

    // A thigh's top: a round column hanging from the hip joint, tilted out a little as legs are.
    static float Thigh(Vector3 p, float side)
    {
        var hip = new Vector3(side * HipHalfWidth, 0f, 0f);
        Vector3 axis = new Vector3(side * 0.08f, -1f, 0f).Normalized();
        Vector3 d = p - hip;
        float along = d.Dot(axis);
        float across = (d - axis * along).Length();
        // Tapering in below the joint, so the real thigh (Leg), which swings, always covers the
        // shape's lower edge whichever way it points.
        float radius = along < 0.075f
            ? Mathf.Lerp(0.086f, 0.07f, Mathf.Clamp(along / 0.075f, 0f, 1f))
            : Mathf.Lerp(0.07f, 0.055f, Mathf.Clamp((along - 0.075f) / 0.06f, 0f, 1f));
        return along < 0f ? Mathf.Sqrt(across * across + along * along) - radius : across - radius;
    }

    static float SmoothMin(float a, float b)
    {
        float h = Mathf.Clamp(0.5f + 0.5f * (b - a) / Blend, 0f, 1f);
        return Mathf.Lerp(b, a, h) - Blend * h * (1f - h);
    }

    static float Field(Vector3 p)
    {
        // The hips: widest at the hip joints (about 32 cm across), flatter in front.
        float f = Ellipsoid(p, new Vector3(0f, 0.035f, -0.005f), new Vector3(0.158f, 0.13f, 0.105f));
        // The waist above them, narrower (about 26 cm), going up inside the shirt.
        f = SmoothMin(f, Ellipsoid(p, new Vector3(0f, 0.2f, 0f), new Vector3(0.13f, 0.13f, 0.098f)));
        // The seat: rounding the back of the hips, about 12 cm behind the joints, its fullest
        // just below them; its lower curve over the thighs goes with the legs (Leg).
        foreach (float side in new[] { -1f, 1f })
            f = SmoothMin(f, Ellipsoid(p, new Vector3(side * 0.062f, -0.005f, -0.045f), new Vector3(0.082f, 0.1f, 0.075f)));
        // The thighs' tops below.
        f = SmoothMin(f, SmoothMin(Thigh(p, -1f), Thigh(p, 1f)));
        return f;
    }

    static Vector3 Gradient(Vector3 p)
    {
        const float e = 0.001f;
        return new Vector3(
            Field(p + Vector3.Right * e) - Field(p - Vector3.Right * e),
            Field(p + Vector3.Up * e) - Field(p - Vector3.Up * e),
            Field(p + Vector3.Back * e) - Field(p - Vector3.Back * e)).Normalized();
    }

    // How far out from the middle, at this height and way round, the outer surface is: found
    // from outside inwards, so low down, where the buttocks and thighs part, it is their outside
    // (and the middle, between the legs, where nothing is there).
    static float RadiusAt(float y, float angle)
    {
        var dir = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
        var centre = new Vector3(0f, y, 0f);
        const float stepIn = 0.003f;
        float outside = 0.4f;
        while (outside > stepIn && Field(centre + dir * (outside - stepIn)) >= 0f)
            outside -= stepIn;
        if (outside <= stepIn)
            return 0.004f;
        float inside = outside - stepIn;
        for (int i = 0; i < 30; i++)
        {
            float mid = 0.5f * (inside + outside);
            if (Field(centre + dir * mid) < 0f)
                inside = mid;
            else
                outside = mid;
        }
        return inside;
    }

    static ArrayMesh Build()
    {
        var points = new Vector3[Heights + 1, Around];
        for (int i = 0; i <= Heights; i++)
        {
            float y = Mathf.Lerp(Bottom, Top, (float)i / Heights);
            for (int k = 0; k < Around; k++)
            {
                float a = Mathf.Tau * k / Around;
                points[i, k] = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * RadiusAt(y, a) + new Vector3(0f, y, 0f);
            }
        }

        var st = new SurfaceTool();
        st.Begin(Godot.Mesh.PrimitiveType.Triangles);
        void Vertex(Vector3 p, Vector3? normal = null)
        {
            st.SetNormal(normal ?? Gradient(p));
            st.AddVertex(p);
        }
        // Wound clockwise seen from outside (Godot's front faces): round the way the angle grows
        // (from +Z towards +X), going up.
        for (int i = 0; i < Heights; i++)
            for (int k = 0; k < Around; k++)
            {
                int n = (k + 1) % Around;
                Vector3 a = points[i, k], b = points[i + 1, k], c = points[i + 1, n], d = points[i, n];
                Vertex(a); Vertex(b); Vertex(c);
                Vertex(a); Vertex(c); Vertex(d);
            }
        // The ends: the bottom between the legs and the top inside the shirt, closed with fans.
        var low = new Vector3(0f, Bottom + 0.01f, 0f);
        var high = new Vector3(0f, Top, 0f);
        for (int k = 0; k < Around; k++)
        {
            int n = (k + 1) % Around;
            Vertex(low, Vector3.Down); Vertex(points[0, k], Vector3.Down); Vertex(points[0, n], Vector3.Down);
            Vertex(high, Vector3.Up); Vertex(points[Heights, n], Vector3.Up); Vertex(points[Heights, k], Vector3.Up);
        }
        return st.Commit();
    }
}
