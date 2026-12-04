using Godot;
using System.Collections.Generic;

// The contact on the blade (ContactPopup): where on the rubber the ball first touches in the
// contact step, and for each touch style of the hidden step where it leaves the rubber and how
// long it stays on, all three set by hand in the popup:
//  - the first touch moves the ball over the face in the contact step (the racket stays);
//  - where it leaves sets the way the racket brushes (the ball rides along the rubber against the
//    brush) and, with the time, how fast: the racket speed that makes it ride that far;
//  - the time on the blade sets the path's angle to the face (PoseSequence.AngleFor): long is a
//    thin brush (spin, less force), short a hit through the ball (the smash).
// What each makes of the ball is worked out with the game's own hit (Ball.Analyse), and its spin
// level and brush kept on the touch for the game (PoseSequence.Touch).
public partial class PoseLab
{
    ContactPopup contactPopup;
    int pickedTouch;

    const float MaxTouchSpeed = 40f; // m/s: no racket goes faster

    void WireContactPopup()
    {
        contactPopup.FirstMoved = MoveFirstTouch;
        contactPopup.EndMoved = MoveTouchEnd;
        contactPopup.TimeSet = SetTouchTime;
        contactPopup.TouchPicked = i => { pickedTouch = i; UpdateContact(); };
        contactPopup.TouchAdded = AddTouchStyle;
        contactPopup.TouchRemoved = RemoveTouchStyle;
        contactPopup.TouchReset = ResetTouchStyle;
        contactPopup.EditEnded = () =>
        {
            sequence.ShapeHidden();
            RefreshSteps();
        };
    }

    void ShowBladeTouch(bool open) => contactPopup?.Show(BladeTouch(), open);

    // The contact as the touch needs it: the contact step, own frame to paddle space and back,
    // the racket's middle, the hitting face's normal, the way the racket came in, the ball coming,
    // the first touch on the face and the face's side, the swing's speed at the ball (or null
    // without a move into the contact and a finish).
    record TouchFrame(int C, Basis ToPaddle, Basis ToOwn, Vector3 At, Vector3 N, Vector3 Into, Vector3 Coming,
                      Vector2 First, float Side, float? Speed, float Weight, float BallOff);

    TouchFrame Frame()
    {
        int c = sequence.ContactIndex;
        if (c < 0)
            return null;
        Dictionary<string, float> v = sequence.Steps[c].Values;
        Dictionary<string, float> keep = pose;
        pose = v;
        Basis toOwn = RacketBasis;
        pose = keep;
        Basis toPaddle = toOwn.Inverse();
        Vector3 at = PoseRig.RacketAt(v);
        var ballAt = new Vector3(v.GetValueOrDefault("ball.x"), v.GetValueOrDefault("ball.y"), v.GetValueOrDefault("ball.z"));
        Vector3 into = c >= 1 ? at - PoseRig.RacketAt(sequence.Steps[c - 1].Values) : Vector3.Zero;
        Vector3 n = HittingFace(v, into);
        float side = (toPaddle * n).Z >= 0f ? 1f : -1f;
        Vector3 ball = toPaddle * (ballAt - at);
        float? speed = ContactResult() is { } r ? r.Racket.Length() : null;
        float weight = weightBox != null ? (float)weightBox.Value : Human.DefaultBodyMass;
        return new TouchFrame(c, toPaddle, toOwn, at, n, into.Length() > 1e-3f ? into : n, IsServe ? new Vector3(0f, -2f, 0f) : -n * 2f,
                              new Vector2(ball.X, ball.Y), side, speed, weight, Mathf.Abs(ball.Z) - (FaceOut + Ball.Radius));
    }

    Vector3 Along(TouchFrame f, Vector3 u) => u - f.N * u.Dot(f.N);

    // The racket at this velocity (own frame) meeting the ball, the ball on it this long: how far
    // the ball's centre rides along the face (own frame) and the ball after.
    (Vector3 Ride, BallState After) Simulate(TouchFrame f, Vector3 racket, float ms)
    {
        var ballIn = new BallState(f.At + f.N * (Ball.Radius + 0.006f), f.Coming, Vector3.Zero);
        BallState after = Ball.Analyse(ballIn, f.N, racket, Ball.RubberGrip, f.Weight).After;
        Vector3 ride = (Along(f, f.Coming - racket) + Along(f, after.Velocity - racket)) * 0.5f * ms * 0.001f;
        return (ride, after);
    }

    // The racket brushing along the face at this velocity (own frame), driving into the ball as
    // the time's angle has it (no steeper than 80 degrees, so a short time still brushes a little).
    Vector3 RacketFor(TouchFrame f, Vector3 brushing, float ms) =>
        brushing + f.N * brushing.Length() * Mathf.Tan(Mathf.DegToRad(Mathf.Min(PoseSequence.AngleFor(ms), 80f)));

    Vector2 OnFace(TouchFrame f, Vector3 own)
    {
        Vector3 p = f.ToPaddle * own;
        return new Vector2(p.X, p.Y);
    }

    // A touch worked out: where the ball leaves, the ball after, the racket's speed, and what
    // cannot be (or null). As its style makes it (the style's brush at the swing's speed, at its
    // time's angle) until it is edited by hand; then the racket brush that makes the ball ride
    // where it was put in that time, found by Newton's method on the game's hit. Its spin level
    // and brush are put on it for the game: the style's own, or what the edit makes.
    (Vector2 End, BallState After, float Speed, string Warning) Resolve(TouchFrame f, PoseSequence.Touch t)
    {
        float swing = f.Speed ?? 3f;
        var (level, brushing) = PoseSequence.SpinOf(t.Ending);
        if (!t.Edited || t.Ride is not { Length: 2 })
        {
            float a = Mathf.DegToRad(PoseSequence.AngleFor(t.Ms));
            Vector3 dir = Along(f, BrushPath(f.N, f.Into, brushing, level)).Normalized();
            var (ride, after) = Simulate(f, (dir * Mathf.Cos(a) + f.N * Mathf.Sin(a)) * swing, t.Ms);
            Vector2 made = OnFace(f, ride);
            t.Ride = new[] { made.X, made.Y };
            t.Spin = level.ToString().ToLowerInvariant();
            t.Brush = PoseSequence.Touch.IdOf(brushing);
            return (f.First + made, after, swing, null);
        }

        var target = new Vector2(t.Ride[0], t.Ride[1]);
        Vector3 Brushing(Vector2 p) => f.ToOwn * new Vector3(p.X, p.Y, 0f);
        Vector2 Rides(Vector2 p) => OnFace(f, Simulate(f, RacketFor(f, Brushing(p), t.Ms), t.Ms).Ride);
        // Start: the ball rides about as fast as it and the racket slide past each other.
        Vector2 u = OnFace(f, Along(f, f.Coming)) - target / (t.Ms * 0.001f);
        for (int i = 0; i < 40; i++)
        {
            Vector2 got = Rides(u), miss = got - target;
            if (miss.Length() < 1e-5f)
                break;
            const float h = 0.01f;
            Vector2 dx = (Rides(u + new Vector2(h, 0f)) - got) / h, dy = (Rides(u + new Vector2(0f, h)) - got) / h;
            float det = dx.X * dy.Y - dy.X * dx.Y;
            if (Mathf.Abs(det) < 1e-9f)
                break;
            var step = new Vector2((-miss.X * dy.Y + miss.Y * dy.X) / det, (-dx.X * miss.Y + dx.Y * miss.X) / det);
            if (step.Length() > 5f)
                step = step.Normalized() * 5f;
            u += step;
            if (u.Length() > MaxTouchSpeed)
                u = u.Normalized() * MaxTouchSpeed;
        }
        Vector3 racket = RacketFor(f, Brushing(u), t.Ms);
        var (rideBy, afterBy) = Simulate(f, racket, t.Ms);
        Vector2 achieved = OnFace(f, rideBy);
        string warning = null;
        if (achieved.DistanceTo(target) > 0.002f)
            warning = $"in {t.Ms:F1} ms the ball cannot leave where you put it (it leaves {achieved.DistanceTo(target) * 100f:F1} cm away): give it a longer time, or bring the end nearer the first touch";
        else if (racket.Length() > MaxTouchSpeed)
            warning = $"that needs the racket at {racket.Length():F0} m/s, faster than any player";

        // For the game: the level from the time, the brush the nearest of the four ways.
        PoseSequence.SpinLevel spinLevel = PoseSequence.Touch.LevelFor(t.Ms);
        t.Spin = spinLevel.ToString().ToLowerInvariant();
        Vector3 way = Brushing(u).Normalized();
        PoseSequence.Brush nearest = PoseSequence.Brush.AsMade;
        float best = -2f;
        foreach (PoseSequence.Brush b in new[] { PoseSequence.Brush.Top, PoseSequence.Brush.Back, PoseSequence.Brush.SideLeft, PoseSequence.Brush.SideRight })
        {
            float dot = Along(f, BrushPath(f.N, f.Into, b, PoseSequence.SpinLevel.Heavy)).Normalized().Dot(way);
            if (dot > best)
                (best, nearest) = (dot, b);
        }
        t.Brush = spinLevel == PoseSequence.SpinLevel.None ? null : PoseSequence.Touch.IdOf(nearest);
        return (f.First + achieved, afterBy, racket.Length(), warning);
    }

    ContactPopup.BladeTouch BladeTouch()
    {
        if (Frame() is not { } f)
            return null;
        int c = f.C;
        var notes = new List<string>();
        string bring = sequence.Steps[c].Meets ? "the blade does not reach it as the arm is" : "tick \"meets the ball\" to bring the blade to it";
        if (((f.First - HeadCentre) / HeadHalf).Length() > 1f)
            notes.Add($"The ball is past the edge of the blade in this step: {bring}.");
        else if (f.BallOff > 0.005f)
            notes.Add($"The ball is {f.BallOff * 100f:F1} cm off the rubber in this step: {bring}.");

        if (ContactResult() is not { } r)
        {
            notes.Add("Make the finish step (a step before the contact and one after it): then where the ball leaves, how long it stays on and the touch styles.");
            return new ContactPopup.BladeTouch(c, f.First, null, f.Side, float.NaN, "", string.Join("\n", notes), new List<ContactPopup.TouchView>(), -1);
        }

        // The swing as made: where the ball leaves with the visible path into the contact.
        float dwell = PoseSequence.DwellMs(r.Angle);
        Vector3 madeRide = (Along(f, f.Coming - r.Racket) + Along(f, r.Contact.After.Velocity - r.Racket)) * 0.5f * dwell * 0.001f;
        Vector2 last = f.First + OnFace(f, madeRide);
        string kind = r.Angle >= 70f ? "a hit through the ball: short on the blade, all force"
            : r.Angle >= 30f ? "half brush, half push"
            : "a thin brush: long on the blade, the most spin, less force";
        string result = $"The swing as made: racket {r.Racket.Length():F1} m/s, its path {r.Angle:F0}° to the face ({kind}), the ball on the blade {dwell:F1} ms: "
            + $"{(SpinWords(r.Contact.After) is { Length: > 0 } w ? w : "no spin")}, ball {r.Contact.After.Velocity.Length():F1} m/s.";

        // The touch styles.
        var views = new List<ContactPopup.TouchView>();
        List<PoseSequence.Touch> touches = sequence.Touches;
        foreach (PoseSequence.Touch t in touches)
        {
            var (end, after, speed, warning) = Resolve(f, t);
            string words = SpinWords(after);
            string brushWords = t.Brush == null ? "" : $", brushed {(t.Brush is "left" or "right" ? "across to the " + t.Brush : t.Brush == "top" ? "up (topspin)" : "down (backspin)")}";
            views.Add(new ContactPopup.TouchView(t.Words, t.Ending, end, t.Ms,
                $"{(words == "" ? "no spin" : words)}, ball {after.Velocity.Length():F1} m/s; racket {speed:F1} m/s; rides {end.DistanceTo(f.First) * 100f:F1} cm. "
                + $"In the game: {t.Spin} spin{brushWords}.", warning));
        }
        pickedTouch = touches.Count == 0 ? -1 : Mathf.Clamp(pickedTouch, 0, touches.Count - 1);
        if (touches.Count == 0)
            notes.Add("No touch styles: the finish shows the real spin. Add one to hide it behind the finish.");
        return new ContactPopup.BladeTouch(c, f.First, last, f.Side, dwell, result, string.Join("\n", notes), views, pickedTouch);
    }

    // The first touch moved on the face: the ball put there in the contact step, on the rubber
    // (kept inside the edge), the racket where it is.
    void MoveFirstTouch(Vector2 face)
    {
        if (Frame() is not { } f)
            return;
        Vector2 rel = (face - HeadCentre) / (HeadHalf - Vector2.One * EdgeRoom);
        if (rel.Length() > 1f)
            face = HeadCentre + rel.Normalized() * (HeadHalf - Vector2.One * EdgeRoom);
        Vector3 ball = f.At + f.ToOwn * new Vector3(face.X, face.Y, f.Side * (FaceOut + Ball.Radius));
        Dictionary<string, float> v = sequence.Steps[f.C].Values;
        v["ball.x"] = ball.X;
        v["ball.y"] = ball.Y;
        v["ball.z"] = ball.Z;
        if (step == f.C && !playing)
        {
            Hold("ball.x", ball.X);
            Hold("ball.y", ball.Y);
            Hold("ball.z", ball.Z);
            Apply();
        }
        UpdateContact();
    }

    PoseSequence.Touch PickedTouch => pickedTouch >= 0 && pickedTouch < sequence.Touches.Count ? sequence.Touches[pickedTouch] : null;

    void MoveTouchEnd(Vector2 face)
    {
        if (PickedTouch is not { } t)
            return;
        if (Frame() is not { } f)
            return;
        Vector2 ride = face - f.First; // kept from the first touch, so it moves with it
        t.Ride = new[] { ride.X, ride.Y };
        t.Edited = true;
        UpdateContact();
    }

    void SetTouchTime(float ms)
    {
        if (PickedTouch is not { } t)
            return;
        t.Ms = Mathf.Clamp(Mathf.Snapped(ms, 0.05f), PoseSequence.SmashDwellMs, PoseSequence.SpinDwellMs);
        t.Edited = true;
        sequence.ShapeHidden();
        UpdateContact();
    }

    void AddTouchStyle(PoseSequence.Ending e)
    {
        if (sequence.HiddenIndex < 0)
        {
            if (!sequence.HasFinish)
            {
                Status("the touch styles go in a hidden step between the contact and the finish: \"Make the finish step\" first");
                return;
            }
            int was = step;
            sequence.AddHidden(new[] { e });
            if (was > sequence.ContactIndex)
                step = was + 1; // the same step stays picked
        }
        else
        {
            sequence.Touches.Add(PoseSequence.Touch.Of(e));
            sequence.ShapeHidden();
        }
        pickedTouch = sequence.Touches.Count - 1;
        RefreshSteps();
        Status($"touch style added: {PoseSequence.WordsOf(e)}; drag where it leaves the blade and its time (Save to keep it)");
    }

    void RemoveTouchStyle()
    {
        if (PickedTouch is not { } t)
            return;
        sequence.Touches.Remove(t);
        if (sequence.Touches.Count == 0)
        {
            int was = step;
            sequence.RemoveHidden();
            if (was > sequence.ContactIndex)
                step = Mathf.Max(was - 1, 0);
        }
        else
            sequence.ShapeHidden();
        pickedTouch = Mathf.Max(pickedTouch - 1, 0);
        RefreshSteps();
        Status(sequence.Touches.Count == 0 ? "no touch styles left: the hidden step is gone, the finish shows the real spin" : $"touch style removed: {t.Words}");
    }

    void ResetTouchStyle()
    {
        if (PickedTouch is not { } t)
            return;
        sequence.Touches[pickedTouch] = PoseSequence.Touch.Of(t.Ending);
        sequence.ShapeHidden();
        RefreshSteps();
        Status($"touch style {PoseSequence.WordsOf(t.Ending)} back as its style makes it");
    }

    // The spin after a contact in words: "45 rev/s backspin + 12 rev/s sidespin left" ("" for none).
    static string SpinWords(BallState after)
    {
        var (top, side) = SpinParts(after);
        return (Mathf.Abs(top) >= 1f ? $"{Mathf.Abs(top):F0} rev/s {(top > 0f ? "topspin" : "backspin")}" : "")
            + (Mathf.Abs(side) >= 3f ? $"{(Mathf.Abs(top) >= 1f ? " + " : "")}{Mathf.Abs(side):F0} rev/s sidespin {(side < 0f ? "left" : "right")}" : "");
    }
}
