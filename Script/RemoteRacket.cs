using Godot;

// The phone as the player's racket (PhoneHost feeds it, Blade reads it): the phone's motion,
// sent raw from its gravity, gyroscope and accelerometer sensors, turned into what the mouse
// gives otherwise. Played like a real racket, without touching the screen.
//
// The player grips the phone as the racket: the phone is the handle and the blade, upright in a
// shakehand grip, the screen as the racket's face towards the table.
//  - Where the racket is: the phone has no idea where it is in the room (no camera), but it
//    knows its angles well (the gyroscope, gravity). Sweeping the arm across turns the phone
//    about the vertical: that moves the racket across (on the arm's lever, scaled by the
//    player's speed setting on the phone). Slow moves place the racket; a fast swing does not
//    move it. Its height is not the phone's: the blade goes to the coming ball's height (Blade).
//  - The blade is held as the phone is (Held): the phone is the racket, its screen the red
//    (forehand) face, its back the black (backhand) one, its bottom the handle and its top the
//    nose. Its turn in the room is kept from the gyroscope and steadied by gravity; which way
//    the table is, from the hold in the middle (the screen towards the player, or the table).
//    The face towards the table plays: the red, a forehand; the black, a backhand.
//  - The middle: the ready position. It is taken by itself when the phone is held still for a
//    moment at the start and after each point (Recentre), so no button is needed (the phone's
//    Centre button still forces it).
//  - The stroke: a quick swing plays it, as the ball comes (it counts for a moment after,
//    ArmedFor, so it can come a little before the ball). Swinging upward is a drive (the left
//    mouse button), downward a cut (the right one); how fast the phone turns sets the power. A
//    gentle move is a block; a phone held still plays nothing.
// Which way round the phone's sensors count (it differs between phones and engine versions) is
// found from the motion itself (Signs): a turn the gyroscope measures must move gravity across
// the phone the matching way, and the accelerometer held still must agree with gravity.
// The controller's switches turn the across and the tip the other way round, and drive / cut.
public static class RemoteRacket
{
    // One to one: the racket on the table moves as far as the phone in the hand (Offset, metres).
    // A move across turns the phone (the forearm swings about the elbow): the turn places it.
    const float ArmLever = 0.35f;         // m: sweeping the arm turns the phone; the hand moves this much per radian
    const float MaxTurn = 1.2f;           // radians: the farthest a turn counts (about 70 degrees)
    const float FaceSmoothing = 25f;      // per second, steadying the blade's angle
    const float FlickStart = 4f;          // rad/s: slower is not a swing (and still places the racket)
    const float FlickFull = 14f;          // rad/s: a swing this fast is full power
    const float SwingUpDown = 0.25f;      // m/s up / down over a swing that makes it a drive / cut
    const float ArmedFor = 0.4f;          // seconds a swing stays ready for the ball
    const float Smoothing = 18f;          // per second, steadying the racket against the hand's shake
    const float Silence = 1.5f;           // seconds without a message: the phone is taken as gone
    const float StillTurn = 0.25f;        // rad/s: slower counts as held still
    const float StillPush = 0.4f;         // m/s²: a smaller push counts as held still
    const float CentreAfter = 0.6f;       // seconds still before the middle is taken, when it is due

    // None: the phone did not move, it plays nothing (the ball goes by); Block: it moved gently.
    public enum Stroke { None, Block, Drive, Cut }

    const float MoveStart = 1.2f;         // rad/s of turn that is a deliberate move, not the hand's shake
    const float MovePush = 1.5f;          // m/s² of push that is a deliberate move
    static double movedAt = -100.0;       // when the phone last moved deliberately

    public static bool Active { get; private set; }

    // A racket phone is connected (PhoneHost): the phone racket mode. The racket is the phone's
    // alone then, even while its messages pause: the mouse neither places it nor plays strokes
    // (no button presses, short or long); the swing alone does.
    public static bool Linked { get; set; }
    public static bool InUse => Linked || Active;
    public static Vector2 Aim { get; private set; } = new(0.5f, 0.5f); // 0..1 across and down, as the mouse
    public static Vector2 Offset { get; private set; }                  // metres from the middle: to the player's right (up: none)
    // Metres the racket has gone towards the table from the ready spot (back from it: below 0),
    // from the hand's moves in and out (as far, times the player's In / out speed on the phone).
    public static float Depth { get; private set; }
    // The player's switch on the phone: the racket reaches in and out to the ball by itself.
    public static bool AutoDepth => (Last.Flags & PhoneProtocol.Flags.AutoDepth) != 0;
    // The racket's turn in the room (x to the player's right, y up, -z towards the table), as the
    // phone is held: racket space (handle -y, red face -z) is the phone's (top +y, screen +z)
    // turned half round its length (Paddle.Held).
    public static Quaternion Held { get; private set; } = Quaternion.Identity;
    // Held in the middle (the ready hold): the hand is where the racket held so puts it.
    public static Quaternion Ready { get; private set; } = Quaternion.Identity;
    // The red (forehand) face, the screen, is towards the table: a forehand; else a backhand.
    public static bool FrontForward { get; private set; } = true;
    // Held as angles, for reading: X tipped back, Y turned left, Z rolled anticlockwise.
    public static Vector3 Face => new Basis(Held).GetEuler(EulerOrder.Yxz);
    public static PhoneProtocol.Motion Last { get; private set; }

    // The phone's turn in the room, from the phone to the room's x to the player's right, y up
    // and -z towards the table (the middle's way, as the face is held then).
    static Quaternion orient = Quaternion.Identity;
    static readonly Quaternion RacketInPhone = new(Vector3.Up, Mathf.Pi); // racket space to the phone's
    static bool calibrated, recentreDue;
    static float stillTime;
    static Vector3 gyroBias;             // the gyroscope's own drift, learnt while still
    static float yaw;                    // turned about the vertical since the middle (left positive)
    static double lastMessage = -100.0;
    static Stroke flick;
    static float flickPeak;
    static double flickAt = -100.0;
    static bool consumed, swinging;
    static float swingUp;                // up / down speed built over the swing so far (m/s)
    static float gyroVote = 1f, accelVote = 1f;  // evidence for the sensors' signs (-1..1)
    static float gyroSign = 1f, accelSign = 1f;  // the gyroscope / accelerometer as Signs found them
    static Vector3 lastGravity;
    static float lastAt;                 // the phone's time in its last message
    static bool timed;                   // lastAt holds a message
    static Quaternion middle = Quaternion.Identity; // orient in the middle: the turn across is from it

    // The hand's moves towards the table and back, from the accelerometer: its push turned into
    // the room by the phone's own turn (the gyroscope's, which does not lag as Android's gravity
    // does in a turn), less gravity, summed into a speed and that into a way gone. The speed is
    // nothing whenever the phone is held still a moment, so the sum cannot run away; a swing
    // (its pushes are the stroke's) is not counted.
    const float MaxHandDepth = 1.2f;     // m: the farthest the hand's move counts, in or out
    static float handDepth, depthSpeed;  // m, m/s: towards the table positive
    static float gravityStrength = 9.81f; // the accelerometer's reading lying still (its own scale)

    static double Now => Time.GetTicksMsec() / 1000.0;

    // A motion from the phone, on the game's thread.
    public static void Feed(PhoneProtocol.Motion m, double delta)
    {
        // The time since the phone's last reading, on the phone's own clock: messages come
        // bunched or spread by the radio, the host's frame time does not say how far apart
        // they were read. (A phone without the clock: the host's frame time.)
        float dt = Mathf.Clamp((float)delta, 0f, 0.1f);
        if (m.At > 0f)
        {
            dt = timed ? Mathf.Clamp(m.At - lastAt, 0f, 0.1f) : 0f;
            lastAt = m.At;
            timed = true;
        }
        Last = m;
        lastMessage = Now;
        Active = true;
        // Godot gives gravity pointing down, the accelerometer the same way round (gravity
        // included): what is left is the phone's own push, the other way round.
        Vector3 g = m.Gravity.LengthSquared() > 0.01f ? m.Gravity.Normalized() : Vector3.Down;
        Vector3 up = -g;
        Signs(m, g, dt);
        Vector3 gyro = gyroSign * m.Gyro - gyroBias;
        Vector3 push = m.Accel.LengthSquared() > 0.01f ? -(accelSign * m.Accel - m.Gravity) : Vector3.Zero;
        float speed = gyro.Length();

        if (speed >= MoveStart || push.Length() >= MovePush)
            movedAt = Now;
        bool still = speed < StillTurn && push.Length() < StillPush;
        stillTime = still ? stillTime + dt : 0f;
        if (stillTime > 0.3f)
            gyroBias = gyroBias.Lerp(gyroSign * m.Gyro, 1f - Mathf.Exp(-0.5f * dt));

        // The middle: at the start, after a point once held still, or when the phone asks.
        bool towardsMe = (m.Flags & PhoneProtocol.Flags.SwapUpDown) != 0;
        if (!calibrated || (m.Flags & PhoneProtocol.Flags.Calibrate) != 0 || (recentreDue && stillTime > CentreAfter))
            Centre(g, towardsMe, m.Mag);
        Track(g, gyro, speed, dt);
        // (The compasses only say which way the table is in the middle (Centre); while playing the
        // racket goes by the gyroscope alone, calibrated on the phone: nothing pulls it.)
        compass = Compass(g, m.Mag, out _);
        Held = Held.Slerp((orient * RacketInPhone).Normalized(), 1f - Mathf.Exp(-FaceSmoothing * dt)).Normalized();
        float facing = (Held * Vector3.Forward).Z; // the red face's normal: below 0 towards the table
        if (FrontForward ? facing > 0.2f : facing < -0.2f)
            FrontForward = !FrontForward;

        // Placing the racket by the phone's angles only. (Its moves through space, worked out from
        // the accelerometer, were tried: while the phone turns, Android's gravity lags the
        // accelerometer by metres a second squared, which counted as moves of a metre and more.)
        // The turn about the vertical from the middle's: read off the phone's turn in the room
        // (kept by the gyroscope, steadied by gravity and the compass), not summed step by step.
        // A swing does not move the racket while it lasts; after it, the racket is where the arm
        // is again, so swings leave nothing behind. (Summed, the parts of a swing too fast to
        // count left a little turn each time: the racket crept aside swing by swing.)
        if (speed < FlickStart)
            yaw = Mathf.Clamp(TurnedAboutVertical(), -MaxTurn, MaxTurn);

        // In and out: the hand's push along the room (towards the table is -z).
        if (m.Accel.LengthSquared() > 0.01f)
        {
            Vector3 force = orient * (-(accelSign * m.Accel)); // holding it up: +9.8 up when still
            if (stillTime > 0.3f)
                gravityStrength = Mathf.Lerp(gravityStrength, force.Length(), 1f - Mathf.Exp(-1f * dt));
            float inward = -(force - Vector3.Up * gravityStrength).Z;
            // Held still a moment (or swinging): not moving in or out. (Not sooner: in the middle
            // of a smooth move the hand hardly speeds up or slows down, and looks still.)
            if (stillTime > 0.25f || speed >= FlickStart)
                depthSpeed = 0f;
            else
                depthSpeed = (depthSpeed + inward * dt) * Mathf.Exp(-0.5f * dt);
            handDepth = Mathf.Clamp(handDepth + depthSpeed * dt, -MaxHandDepth, MaxHandDepth);
            if (Mathf.Abs(handDepth) >= MaxHandDepth)
                depthSpeed = 0f;
        }
        Depth = handDepth * m.DepthGain; // one to one, times the player's In / out speed

        // Where the hand is from the middle, in metres: the arm's sweep (the turn on its lever)
        // across. (Not up / down: tipping or turning the phone over is the blade's angle, not
        // its height.)
        float across = -ArmLever * yaw; // to the player's right positive
        // Held with the screen towards the player, the sweep counts the other way round (as
        // players found it), and the switch turns it round again.
        if (towardsMe)
            across = -across;
        if ((m.Flags & PhoneProtocol.Flags.SwapAcross) != 0)
            across = -across;
        // The player's speed setting on the phone (Left / right).
        var wanted = new Vector2(across * m.AcrossGain, 0f);
        Offset = Offset.Lerp(wanted, 1f - Mathf.Exp(-Smoothing * dt));
        Aim = new Vector2(Mathf.Clamp(0.5f + Offset.X / 2.2f, 0f, 1f), 0.5f);

        Swing(m, gyro, speed, push.Dot(up), dt);
    }

    // Which way round the sensors count. Gravity is fixed in the room, so seen from the turning
    // phone it moves by -(turn x gravity): when the gyroscope's turns move it the other way, the
    // gyroscope counts the other way round. The accelerometer held still reads gravity: pointing
    // the other way, it counts the other way round. Each sign flips only on clear evidence.
    static void Signs(PhoneProtocol.Motion m, Vector3 g, float dt)
    {
        if (lastGravity != Vector3.Zero && dt > 0f)
        {
            Vector3 moved = (g - lastGravity) / dt;
            Vector3 expected = -m.Gyro.Cross(g);
            if (m.Gyro.Length() > 0.6f && moved.Length() > 0.3f && expected.Length() > 0.3f)
                gyroVote = Mathf.Clamp(gyroVote + moved.Normalized().Dot(expected.Normalized()) * dt * 3f, -1f, 1f);
        }
        lastGravity = g;
        if (m.Accel.LengthSquared() > 25f && m.Gravity.LengthSquared() > 25f && m.Gyro.Length() < 0.3f)
            accelVote = Mathf.Clamp(accelVote + Mathf.Sign(m.Accel.Dot(m.Gravity)) * dt, -1f, 1f);
        if (gyroVote < -0.4f && gyroSign > 0f || gyroVote > 0.4f && gyroSign < 0f)
        {
            gyroSign = -gyroSign;
            gyroBias = -gyroBias;
            DebugOverlay.Log($"phone racket: its gyroscope counts the other way round (now {gyroSign:+0;-0})");
        }
        if (accelVote < -0.4f && accelSign > 0f || accelVote > 0.4f && accelSign < 0f)
        {
            accelSign = -accelSign;
            DebugOverlay.Log($"phone racket: its accelerometer counts the other way round (now {accelSign:+0;-0})");
        }
    }

    // What the racket reads, for the host's corner: the turn, the move and the tip from the middle.
    public static string Describe() =>
        $"turned {Mathf.RadToDeg(yaw):+0;-0}° (left +), " +
        $"racket {Offset.X * 100f:+0;-0} cm right {Depth * 100f:+0;-0} cm in (speed {Last.AcrossGain:0.00}x / {Last.DepthGain:0.00}x), " +
        $"blade open {Mathf.RadToDeg(Face.X):+0;-0}° turned {Mathf.RadToDeg(Face.Y):+0;-0}° (left +) nose {Mathf.RadToDeg(Face.Z):+0;-0}°, sensors gyro {gyroSign:+0;-0} accel {accelSign:+0;-0}, table by {(compass ? "compass" : "grip")}";

    // A swing: how fast the phone turns sets the power, which way it goes up or down (from its
    // pushes over the swing, however it is held) whether it is a drive or a cut; when that is
    // unclear, which way its top tips.
    static void Swing(PhoneProtocol.Motion m, Vector3 gyro, float speed, float pushUp, float dt)
    {
        if (speed < FlickStart)
        {
            swinging = false;
            return;
        }
        if (!swinging)
        {
            swinging = true;
            swingUp = 0f;
        }
        swingUp += pushUp * dt;
        bool swap = (m.Flags & PhoneProtocol.Flags.SwapFlick) != 0;
        Stroke way = Stroke.None;
        if (Mathf.Abs(swingUp) >= SwingUpDown)
            way = swingUp > 0f ? Stroke.Drive : Stroke.Cut;
        else if (Mathf.Abs(gyro.X) >= 0.3f * speed)
            way = gyro.X > 0f ? Stroke.Drive : Stroke.Cut;
        if (way == Stroke.None)
            return;
        if (swap)
            way = way == Stroke.Drive ? Stroke.Cut : Stroke.Drive;
        if (way != flick || Now - flickAt > ArmedFor || consumed)
        {
            flick = way;
            flickPeak = 0f;
            consumed = false;
        }
        flickPeak = Mathf.Max(flickPeak, speed);
        flickAt = Now;
    }

    // The hold now is the middle: the face held (the screen, or its back when the player holds
    // the screen towards themselves) is towards the table, however it is tipped.
    static void Centre(Vector3 g, bool towardsMe, Vector3 mag)
    {
        Vector3 face = towardsMe ? Vector3.Forward : Vector3.Back; // out of the face, on the phone
        Vector3 ahead = face - g * g.Dot(face);
        // Lying (nearly) flat, say put down on the table, the face shows no way to the table: the
        // middle is not taken from that (it would turn the room round); held up again, it is.
        if (ahead.LengthSquared() < 0.25f && calibrated)
            return;
        if (ahead.LengthSquared() < 0.04f)
            ahead = Vector3.Up - g * g.Dot(Vector3.Up); // lying flat: its top is ahead instead
        bool flat = ahead.LengthSquared() < 0.25f;
        ahead = ahead.Normalized();
        // Phone to room: down is g, ahead -z, to the right x (down across ahead).
        var toPhone = new Basis(g.Cross(ahead).Normalized(), -g, -ahead);
        orient = toPhone.Transposed().GetRotationQuaternion().Normalized();
        // The compass, when there is one, says better than the grip which way the table is.
        if (Compass(g, mag, out float off))
            orient = (new Quaternion(Vector3.Up, off) * orient).Normalized();
        Held = (orient * RacketInPhone).Normalized();
        FrontForward = (Held * Vector3.Forward).Z < 0f;
        Ready = Held;
        middle = orient;
        yaw = 0f;
        handDepth = depthSpeed = 0f; // the ready spot
        // At the start (or taken lying flat) it is taken again once the phone is held still in
        // the ready position.
        recentreDue = !calibrated || flat;
        calibrated = true;
    }

    // Keeps the phone's turn in the room: the gyroscope's turn added on (the phone's own
    // frame), and gravity pulling the tilt back where the gyroscope drifts. Gravity lags while
    // the phone turns fast, so it pulls only a little then.
    static void Track(Vector3 g, Vector3 gyro, float speed, float dt)
    {
        if (speed > 1e-4f && dt > 0f)
            orient = (orient * new Quaternion(gyro / speed, speed * dt)).Normalized();
        Vector3 down = orient * g;
        Vector3 axis = down.Cross(Vector3.Down);
        if (axis.LengthSquared() < 1e-10f)
            return;
        float pull = Mathf.Min(1f, (speed < 2f ? 3f : 0.3f) * dt);
        orient = (new Quaternion(axis.Normalized(), down.AngleTo(Vector3.Down) * pull) * orient).Normalized();
    }

    static bool compass; // the compasses set which way the table is (else the grip's guess)

    // How far (radians about the vertical, anticlockwise from above) the phone's turn in the room
    // is to be turned for the table to be where the compasses say. The host (this device) gives
    // the way to the table by its own compass: stood up, its screen faces the player (its back,
    // the table); lying down, its top points to the table. The phone's compass gives north in the
    // phone. False without compasses (a PC host, an older phone) or near iron (the two fields
    // differ much, or are not the earth's).
    static bool Compass(Vector3 g, Vector3 phoneField, out float off)
    {
        off = 0f;
        Vector3 hostGravity = Input.GetGravity(), hostField = Input.GetMagnetometer();
        float hostStrength = hostField.Length(), phoneStrength = phoneField.Length();
        if (hostGravity.LengthSquared() < 25f || hostStrength < 15f || hostStrength > 100f || phoneStrength < 15f || phoneStrength > 100f
            || phoneStrength / hostStrength is < 0.6f or > 1.6f)
            return false;
        Vector3 hostUp = -hostGravity.Normalized();
        Vector3 Level(Vector3 v, Vector3 up) => v - up * up.Dot(v);
        Vector3 hostNorth = Level(hostField, hostUp);
        Vector3 toTable = Level(Vector3.Forward, hostUp) + Level(Vector3.Up, hostUp);
        if (hostNorth.LengthSquared() < 25f || toTable.LengthSquared() < 0.09f)
            return false;
        hostNorth = hostNorth.Normalized();
        toTable = toTable.Normalized();
        float tableFromNorth = Mathf.Atan2(hostNorth.Cross(toTable).Dot(hostUp), hostNorth.Dot(toTable));
        // North in the room (the table at -z), as the host has it, and as the phone has it.
        Vector3 north = new Basis(Vector3.Up, -tableFromNorth) * Vector3.Forward;
        Vector3 phoneUp = -g;
        Vector3 phoneNorth = Level(phoneField, phoneUp);
        if (phoneNorth.LengthSquared() < 25f)
            return false;
        Vector3 seen = Level(orient * phoneNorth.Normalized(), Vector3.Up);
        if (seen.LengthSquared() < 0.01f)
            return false;
        seen = seen.Normalized();
        off = Mathf.Atan2(seen.Cross(north).Dot(Vector3.Up), seen.Dot(north));
        return true;
    }

    // How far the phone has turned about the vertical since the middle (radians, left +): each of
    // its axes' turn seen from above, the more level the axis the more it counts (an axis
    // standing up shows no turn), so tipping or turning the phone over does not throw it.
    static float TurnedAboutVertical()
    {
        float x = 0f, y = 0f;
        foreach (Vector3 axis in new[] { Vector3.Right, Vector3.Up, Vector3.Back })
        {
            Vector3 was = middle * axis, now = orient * axis;
            was.Y = 0f;
            now.Y = 0f;
            float weight = was.Length() * now.Length();
            if (weight < 1e-4f)
                continue;
            float angle = Mathf.Atan2(was.Cross(now).Y, was.Dot(now));
            x += weight * Mathf.Cos(angle);
            y += weight * Mathf.Sin(angle);
        }
        return x == 0f && y == 0f ? 0f : Mathf.Atan2(y, x);
    }

    // A point is over: the middle is taken again the next time the phone is held still.
    public static void Recentre() => recentreDue = true;

    // Called each frame: a phone gone quiet is no longer the racket.
    public static void Tick()
    {
        if (Active && Now - lastMessage > Silence)
            Active = false;
    }

    public static void Disconnected()
    {
        Active = false;
        timed = false;
        calibrated = false;
        gyroBias = Vector3.Zero;
    }

    // The stroke the phone asks for now and its power 0..1.
    // The ball is played only as the phone moves: a swing in the last moment is a stroke, a
    // gentle move a block / push, and a phone held still plays nothing.
    public static (Stroke Stroke, float Power) Asked()
    {
        if (!Active)
            return (Stroke.None, 0f);
        if (!consumed && flick != Stroke.None && Now - flickAt <= ArmedFor)
            return (flick, Mathf.Clamp((flickPeak - FlickStart) / (FlickFull - FlickStart), 0f, 1f));
        if (Now - movedAt <= ArmedFor)
            return (Stroke.Block, 0f);
        return (Stroke.None, 0f);
    }

    // The swing (or the move) has been played: it counts once.
    public static void Consume()
    {
        consumed = true;
        movedAt = -100.0;
    }
}
