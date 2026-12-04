using Godot;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

// A motion made in the Pose Lab: steps, each a whole pose (every part's values) with the time the
// move into it takes. Saved as JSON in res://Poses/<name>.json, so the game can read it.
//
// Values are in the NPC's own frame, the same for either player: metres and degrees, the table
// centred at the origin, the player behind the -Z end line facing +Z, its right hand at -X. Turns
// are positive to the player's left (anticlockwise seen from above).
public class PoseSequence
{
    public class Step
    {
        public string Name { get; set; } = "";
        public float Duration { get; set; } = 0.3f; // seconds to move here from the step before
        public Dictionary<string, float> Values { get; set; } = new();
        // On the step after the contact: how the swing goes through the ball ("snap" or "soft";
        // none is normal). See FinishStyle.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Finish { get; set; }
        // On the contact step: the spin the contact is shaped for ("none", "light" or "heavy"; not
        // set: the path as made). See SpinLevel.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Spin { get; set; }
        // On the contact step, once shaped for a spin: where the racket was in the steps before and
        // after it (x, y, z each), to go back to the path as made.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float[] Unshaped { get; set; }
        // How the racket turns on the move into this step: "short" as one turn the shortest way
        // round (see TurnFace); none: each of its angles moves on its own.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Turn { get; set; }
        // This step meets the ball (the Pose Lab's contact lock): it is the contact, and while it
        // is edited the blade is kept on the ball (ball.x/y/z) whatever joint moves.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Meets { get; set; }
        // On the contact step: which way the racket brushes the ball ("top", "back", "left",
        // "right"; not set: the way the path goes). See Brush.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Brush { get; set; }
        // Made from a video's moment (the Pose Lab's "Import video..."): "<video>#<stroke>/<moment>",
        // the video's reading kept in user://video/<video>.strokes.json, with the frame.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Video { get; set; }
        // The hidden step, just after the contact: the moment the ball leaves the blade, a few
        // milliseconds after it first touched (the time it rides on the rubber). Too short to see:
        // the finish after it is what the other player sees, the same whatever happened on the
        // blade, so it can be a fake. Touches are the ways the touch can really end (see Touch):
        // the NPC picks one of them at random each time it plays the motion.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Hidden { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<Touch> Touches { get; set; }
        // The first form of the touches: only their styles ("max", "top"...), read as touches.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Endings { get; set; }
        [JsonIgnore]
        public bool ShortTurn
        {
            get => Turn == "short";
            set => Turn = value ? "short" : null;
        }
    }

    // The spin a contact is shaped for: how the racket's path meets the face at the ball (the
    // move into the contact step, and on out of it), the contact point kept where it is.
    //  - None: straight through the ball's middle, square to the face: all push, a "dead" ball;
    //  - Light: half brush, half push;
    //  - Heavy: a thin brush, nearly along the face: much spin, a slower ball.
    // The kind (top, back or side) stays the way the path brushes: up, down or across.
    public enum SpinLevel { AsShaped, None, Light, Heavy }

    // Which way the racket brushes the ball at the contact, which sets the kind of spin: up the
    // back of the ball (topspin), down and under it (backspin), or across it, to the player's left
    // or right (sidespin); AsMade: the way the path goes.
    public enum Brush { AsMade, Top, Back, SideLeft, SideRight }

    // How a touch on the blade can end (the hidden step's endings), each a spin level and brush:
    //  - MaxSpin: the thinnest brush the way the stroke goes (under a serve's ball: backspin;
    //    up a loop: topspin): the most spin, the least force;
    //  - LightSpin: half brush, half push, the way the stroke goes;
    //  - Topspin / Backspin: brushed up the back of the ball / down under it, heavy;
    //  - SideLeft / SideRight: brushed across to the left / right, heavy sidespin;
    //  - NoSpin: through the middle, all push: a "dead" ball that looks like a spinny one.
    public enum Ending { MaxSpin, LightSpin, Topspin, Backspin, SideLeft, SideRight, NoSpin }

    static readonly (Ending Ending, string Id, string Words, SpinLevel Level, Brush Brush)[] EndingTable =
    {
        (Ending.MaxSpin, "max", "max spin", SpinLevel.Heavy, Brush.AsMade),
        (Ending.LightSpin, "light", "light spin", SpinLevel.Light, Brush.AsMade),
        (Ending.Topspin, "top", "topspin", SpinLevel.Heavy, Brush.Top),
        (Ending.Backspin, "back", "backspin", SpinLevel.Heavy, Brush.Back),
        (Ending.SideLeft, "left", "sidespin left", SpinLevel.Heavy, Brush.SideLeft),
        (Ending.SideRight, "right", "sidespin right", SpinLevel.Heavy, Brush.SideRight),
        (Ending.NoSpin, "none", "no spin", SpinLevel.None, Brush.AsMade),
    };

    public static Ending[] AllEndings => System.Array.ConvertAll(EndingTable, e => e.Ending);
    public static string IdOf(Ending e) => System.Array.Find(EndingTable, x => x.Ending == e).Id;
    public static string WordsOf(Ending e) => System.Array.Find(EndingTable, x => x.Ending == e).Words;
    public static (SpinLevel Level, Brush Brush) SpinOf(Ending e)
    {
        var x = System.Array.Find(EndingTable, x => x.Ending == e);
        return (x.Level, x.Brush);
    }
    static Ending? EndingOfId(string id)
    {
        int i = System.Array.FindIndex(EndingTable, x => x.Id == id?.ToLowerInvariant());
        return i >= 0 ? EndingTable[i].Ending : null;
    }

    // A template's endings: a serve can end in its own heavy spin, topspin or sidespin, or none,
    // all behind the same finish; a rally stroke in its own spin (heavy or light), sidespin, or none.
    public static readonly Ending[] ServeEndings = { Ending.MaxSpin, Ending.Topspin, Ending.SideLeft, Ending.SideRight, Ending.NoSpin };
    public static readonly Ending[] StrokeEndings = { Ending.MaxSpin, Ending.LightSpin, Ending.SideLeft, Ending.SideRight, Ending.NoSpin };

    // How long the ball rides on the blade, as the Pose Lab reads a contact: a smash drives
    // straight through the ball (the path square to the face) and it springs straight off; a thin
    // brush (the path along the face) carries it along the rubber, the most spin and the least
    // force; in between with the path's angle to the face. (The game's hit keeps the rubber's
    // measured compression time, Ball.ContactTime; this is how long the stroke keeps the ball on.)
    public const float SmashDwellMs = 1.0f;
    public const float SpinDwellMs = 4.0f;
    public static float DwellMs(float angleToFace) =>
        Mathf.Lerp(SpinDwellMs, SmashDwellMs, Mathf.Clamp(angleToFace, 0f, 90f) / 90f);
    public static float DwellMs(Ending e) => DwellMs(BrushAngle(SpinOf(e).Level));

    // One way the touch on the blade ends (the hidden step's touch styles), set in the Pose Lab's
    // contact popup: the style it started from (an Ending's id), where the ball leaves the face
    // from where it first touched (Ride: x across, y along the blade, metres, paddle space; null
    // until the lab works it out), and how long it was on the blade (Ms). Spin ("none", "light",
    // "heavy") and Brush ("top", "back", "left", "right"; null: the way the swing goes) are what
    // the game serves with: the style's own until the touch is edited by hand, then what the lab
    // makes of the ride and the time.
    public class Touch
    {
        public string Style { get; set; } = "max";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float[] Ride { get; set; }
        public float Ms { get; set; } = SpinDwellMs;
        public string Spin { get; set; } = "heavy";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Brush { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Edited { get; set; } // moved or retimed by hand

        [JsonIgnore]
        public Ending Ending => EndingOfId(Style) ?? Ending.MaxSpin;
        [JsonIgnore]
        public string Words => WordsOf(Ending) + (Edited ? " (yours)" : "");
        [JsonIgnore]
        public SpinLevel Level => System.Enum.TryParse(Spin, true, out SpinLevel l) ? l : SpinLevel.Heavy;
        [JsonIgnore]
        public PoseSequence.Brush Brushing => Brush switch
        {
            "top" => PoseSequence.Brush.Top,
            "back" => PoseSequence.Brush.Back,
            "left" => PoseSequence.Brush.SideLeft,
            "right" => PoseSequence.Brush.SideRight,
            _ => PoseSequence.Brush.AsMade,
        };

        public static string IdOf(PoseSequence.Brush b) => b switch
        {
            PoseSequence.Brush.Top => "top",
            PoseSequence.Brush.Back => "back",
            PoseSequence.Brush.SideLeft => "left",
            PoseSequence.Brush.SideRight => "right",
            _ => null,
        };

        // A touch as its style comes: its spin and brush, and its time on the blade.
        public static Touch Of(Ending e)
        {
            var (level, brush) = SpinOf(e);
            return new Touch { Style = PoseSequence.IdOf(e), Ms = DwellMs(e), Spin = level.ToString().ToLowerInvariant(), Brush = IdOf(brush) };
        }

        // The spin level its time on the blade gives: long is a thin brush, short a hit through.
        public static SpinLevel LevelFor(float ms) => ms >= 3.0f ? SpinLevel.Heavy : ms >= 1.8f ? SpinLevel.Light : SpinLevel.None;
    }

    // The angle of the racket's path to the face (degrees) that keeps the ball this long on the
    // blade (DwellMs the other way round).
    public static float AngleFor(float ms) => 90f * Mathf.Clamp((SpinDwellMs - ms) / (SpinDwellMs - SmashDwellMs), 0f, 1f);

    // The hidden step after the contact (-1: none).
    [JsonIgnore]
    public int HiddenIndex
    {
        get
        {
            int c = ContactIndex;
            return c >= 0 && c + 1 < Steps.Count && Steps[c + 1].Hidden ? c + 1 : -1;
        }
    }

    // The finish: the step after the contact, past the hidden step if there is one.
    [JsonIgnore]
    public int FinishIndex => HiddenIndex >= 0 ? HiddenIndex + 1 : ContactIndex + 1;

    // The hidden step's touches, the list itself (edit it, then ShapeHidden); empty without a
    // hidden step. Styles saved in the first form (Step.Endings) are read as touches.
    [JsonIgnore]
    public List<Touch> Touches
    {
        get
        {
            int h = HiddenIndex;
            if (h < 0)
                return new List<Touch>();
            Step hidden = Steps[h];
            if (hidden.Touches == null)
            {
                hidden.Touches = new List<Touch>();
                foreach (string id in hidden.Endings ?? new List<string>())
                    if (EndingOfId(id) is Ending e)
                        hidden.Touches.Add(Touch.Of(e));
                hidden.Endings = null;
            }
            return hidden.Touches;
        }
    }

    // Puts a hidden step between the contact and the finish with touches of these styles (or
    // gives the one there these). Needs a contact with a step after it.
    public bool AddHidden(IEnumerable<Ending> endings)
    {
        int c = ContactIndex;
        if (c < 0 || c + 1 >= Steps.Count)
            return false;
        if (HiddenIndex < 0)
            Steps.Insert(c + 1, new Step { Name = HiddenName, Hidden = true, Duration = 0f, Values = new Dictionary<string, float>(Steps[c].Values) });
        Steps[c + 1].Touches = new List<Touch>();
        foreach (Ending e in endings)
            Steps[c + 1].Touches.Add(Touch.Of(e));
        Steps[c + 1].Endings = null;
        ShapeHidden();
        return true;
    }

    public void RemoveHidden()
    {
        int h = HiddenIndex;
        if (h < 0)
            return;
        if (h + 1 < Steps.Count)
            Steps[h + 1].Duration += Steps[h].Duration; // its time back to the finish
        Steps.RemoveAt(h);
    }

    public const string HiddenName = "ball leaves the blade (hidden)";

    // The hidden step as the swing plays it: as long as the longest ending keeps the ball on the
    // blade, the racket where the move from the contact to the finish has it by then.
    public void ShapeHidden()
    {
        int h = HiddenIndex;
        if (h < 0)
            return;
        float ms = SmashDwellMs;
        foreach (Touch t in Touches)
            ms = Mathf.Max(ms, t.Ms);
        // Its time comes out of the finish's, so the swing keeps its timing to the millisecond.
        float was = Steps[h].Duration;
        Steps[h].Duration = ms * 0.001f;
        if (h + 1 < Steps.Count)
            Steps[h + 1].Duration = Mathf.Max(Steps[h + 1].Duration + was - Steps[h].Duration, 0.01f);
        Steps[h].Name = HiddenName;
        Steps[h].Values = Sample(StartOf(h));
    }

    [JsonIgnore]
    public Brush ContactBrush
    {
        get => HasFinish ? Steps[ContactIndex].Brush switch
        {
            "top" => Brush.Top,
            "back" => Brush.Back,
            "left" => Brush.SideLeft,
            "right" => Brush.SideRight,
            _ => Brush.AsMade,
        } : Brush.AsMade;
        set
        {
            if (HasFinish)
                Steps[ContactIndex].Brush = value switch
                {
                    Brush.Top => "top",
                    Brush.Back => "back",
                    Brush.SideLeft => "left",
                    Brush.SideRight => "right",
                    _ => null,
                };
        }
    }

    // The path's angle to the face for a level (degrees; 90 straight through the middle).
    public static float BrushAngle(SpinLevel level) => level switch
    {
        SpinLevel.None => 90f,
        SpinLevel.Light => 40f,
        SpinLevel.Heavy => 10f,
        _ => float.NaN,
    };

    [JsonIgnore]
    public SpinLevel ContactSpin
    {
        get => HasFinish && System.Enum.TryParse(Steps[ContactIndex].Spin, true, out SpinLevel l) ? l : SpinLevel.AsShaped;
        set
        {
            if (HasFinish)
                Steps[ContactIndex].Spin = value == SpinLevel.AsShaped ? null : value.ToString().ToLowerInvariant();
        }
    }

    // How the racket goes into and through the contact. The move into the contact step and the
    // one into the step after it (the finish) are timed by it, the other moves eased as before:
    //  - Normal: steady acceleration into the ball, then on through to the finish pose, slowing.
    //  - Snap: the speed held back and let go late, so it is three times the move's average at
    //    the ball; then the forearm brakes hard (SnapBrake) just after it, and the racket runs on
    //    a few centimetres by its own inertia and stops short of the finish pose.
    //  - Soft: a gentle start, the swing braked before the ball (0.6 of the average at contact),
    //    then a slow glide to rest.
    public enum FinishStyle { Normal, Snap, Soft }

    public const float SnapBrake = 500f; // m/s², the racket's deceleration as the forearm stops it

    // What the profile makes of the steps' places and move times (metres, seconds, m/s).
    // Hidden: the hidden step (-1: none), on the way from the contact to the finish (FinishStep).
    public record Swing(FinishStyle Style, int Contact, float InDistance, float InTime, float ContactSpeed, float PeakSpeed,
                        float FinishDistance, float StopDistance, float StopTime, int Hidden = -1, int FinishStep = -1);

    // The contact step: the one marked as meeting the ball (Step.Meets), else the first named
    // "contact...", or in a serve (a ball shown at the start and
    // tossed up) the step after the toss where the racket is nearest the ball, as the game finds
    // it (ServeMotion).
    [JsonIgnore]
    public int ContactIndex
    {
        get
        {
            int locked = Steps.FindIndex(s => s.Meets);
            if (locked >= 0)
                return locked;
            int named = Steps.FindIndex(s => s.Name.ToLowerInvariant().Contains("contact"));
            return named >= 0 ? named : ServeContact();
        }
    }

    int ServeContact()
    {
        static Vector3 BallOf(Step s) => new(s.Values.GetValueOrDefault("ball.x"), s.Values.GetValueOrDefault("ball.y"), s.Values.GetValueOrDefault("ball.z"));
        bool Shown(int i) => Steps[i].Values.GetValueOrDefault("ball.show") > 0.5f;
        if (Steps.Count < 3 || !Shown(0))
            return -1;
        int apex = -1;
        for (int i = 1; i < Steps.Count - 1; i++)
            if (Shown(i) && (apex < 0 || BallOf(Steps[i]).Y > BallOf(Steps[apex]).Y))
                apex = i;
        if (apex < 0 || BallOf(Steps[apex]).Y < BallOf(Steps[apex - 1]).Y + 0.05f)
            return -1;
        int contact = -1;
        float nearest = float.MaxValue;
        for (int i = apex + 1; i < Steps.Count; i++)
        {
            if (Steps[i].Hidden)
                continue; // the ball leaving the blade, not meeting it
            float d = RacketOf(Steps[i]).DistanceTo(BallOf(Steps[i]));
            if (d < nearest)
                (nearest, contact) = (d, i);
        }
        return contact;
    }

    // Whether there is a contact step with a move into it and a step after it to finish on.
    [JsonIgnore]
    public bool HasFinish
    {
        get
        {
            int c = ContactIndex;
            return c >= 1 && FinishIndex < Steps.Count;
        }
    }

    [JsonIgnore]
    public FinishStyle Finish
    {
        get => HasFinish && System.Enum.TryParse(Steps[FinishIndex].Finish, true, out FinishStyle f) ? f : FinishStyle.Normal;
        set
        {
            if (HasFinish)
                Steps[FinishIndex].Finish = value == FinishStyle.Normal ? null : value.ToString().ToLowerInvariant();
        }
    }

    static Vector3 RacketOf(Step s) => PoseRig.RacketAt(s.Values);

    // Cubic from 0 to 1 over 0..1 with these slopes at the ends (monotone for slopes 0..3).
    static float Hermite(float s, float m0, float m1) => (m0 + m1 - 2f) * s * s * s + (3f - 2f * m0 - m1) * s * s + m0 * s;

    // How far into the contact move (0..1) at s (0..1 of its time); its slope at 1 is the
    // contact speed over the move's average.
    static float IntoContact(FinishStyle f, float s) => f switch
    {
        FinishStyle.Snap => s * s * s,
        FinishStyle.Soft => Hermite(s, 0f, 0.6f),
        _ => s * s,
    };

    static float ContactSlope(FinishStyle f) => f switch { FinishStyle.Snap => 3f, FinishStyle.Soft => 0.6f, _ => 2f };

    // The swing worked out for the contact and finish steps, or null without them (or when the
    // racket does not move into the contact).
    public Swing SwingInfo()
    {
        if (!HasFinish)
            return null;
        int c = ContactIndex;
        FinishStyle style = Finish;
        float d1 = RacketOf(Steps[c - 1]).DistanceTo(RacketOf(Steps[c])), t1 = Steps[c].Duration;
        // From the contact to the finish, through the hidden step (the racket's way does not
        // change for it: the finish is played the same whatever happened on the blade).
        int h = HiddenIndex, fin = FinishIndex;
        float d2 = RacketOf(Steps[c]).DistanceTo(RacketOf(Steps[fin])), t2 = Steps[fin].Duration + (h >= 0 ? Steps[h].Duration : 0f);
        if (d1 < 1e-3f || t1 < 1e-4f)
            return null;
        float average = d1 / t1, contact = ContactSlope(style) * average;
        float peak = contact;
        if (style == FinishStyle.Soft)
        {
            for (float s = 0f; s <= 1f; s += 0.01f)
                peak = Mathf.Max(peak, (Hermite(s + 0.005f, 0f, 0.6f) - Hermite(s - 0.005f, 0f, 0.6f)) / 0.01f * average);
        }
        float stop = style switch
        {
            FinishStyle.Snap => Mathf.Clamp(contact * contact / (2f * SnapBrake), Mathf.Min(0.02f, d2), d2),
            FinishStyle.Soft => Mathf.Min(d2, contact * Mathf.Max(t2, 1e-4f) / 2f),
            _ => d2,
        };
        float stopTime = style == FinishStyle.Normal ? t2 : Mathf.Min(contact > 1e-3f ? 2f * stop / contact : t2, t2);
        return new Swing(style, c, d1, t1, contact, peak, d2, stop, stopTime, h, fin);
    }

    public string Name { get; set; } = "";
    public string Grip { get; set; } = "Shakehand";
    public string Frame { get; set; } =
        "own frame: metres and degrees; table centred at the origin; player behind the -Z end line facing +Z, right hand at -X; turns positive to the player's left";
    public List<Step> Steps { get; set; } = new();

    public const string Folder = "res://Poses";

    // Time from the first step to the last.
    public float Length
    {
        get
        {
            float t = 0f;
            for (int i = 1; i < Steps.Count; i++)
                t += Steps[i].Duration;
            return t;
        }
    }

    // When step i is reached.
    public float StartOf(int i)
    {
        float t = 0f;
        for (int k = 1; k <= i && k < Steps.Count; k++)
            t += Steps[k].Duration;
        return t;
    }

    // The pose at this time: each value moves from one step's to the next's, eased in and out
    // (or evenly); the moves into the contact and the finish follow the finish style.
    public Dictionary<string, float> Sample(float time, bool ease = true)
    {
        var pose = new Dictionary<string, float>();
        if (Steps.Count == 0)
            return pose;
        if (Steps.Count == 1 || time <= 0f)
            return new Dictionary<string, float>(Steps[0].Values);

        Swing swing = SwingInfo();
        float t = time;
        for (int i = 1; i < Steps.Count; i++)
        {
            float d = Steps[i].Duration;
            if (t <= d || i == Steps.Count - 1)
            {
                float f = d > 1e-5f ? Mathf.Clamp(t / d, 0f, 1f) : 1f;
                bool shortTurn = Steps[i].ShortTurn;
                if (swing != null && i == swing.Contact)
                    return Blend(Steps[i - 1].Values, Steps[i].Values, IntoContact(swing.Style, f), shortTurn);
                // The hidden step and the finish: one move from the contact to the finish pose.
                if (swing != null && i == swing.Hidden)
                    return Blend(Steps[swing.Contact].Values, Steps[swing.FinishStep].Values, ThroughFinish(swing, Mathf.Min(t, d)), Steps[swing.FinishStep].ShortTurn);
                if (swing != null && i == swing.FinishStep)
                {
                    float since = (swing.Hidden >= 0 ? Steps[swing.Hidden].Duration : 0f) + Mathf.Min(t, d);
                    return Blend(Steps[swing.Contact].Values, Steps[i].Values, ThroughFinish(swing, since), shortTurn);
                }
                if (ease)
                    f = Mathf.SmoothStep(0f, 1f, f);
                return Blend(Reached(i - 1, swing), Steps[i].Values, f, shortTurn);
            }
            t -= d;
        }
        return Reached(Steps.Count - 1, swing);
    }

    // How far from the contact to the finish pose (0..1) the racket is, t seconds after contact.
    static float ThroughFinish(Swing swing, float t)
    {
        if (swing.FinishDistance < 1e-4f || swing.StopDistance < 1e-5f)
            return swing.FinishDistance < 1e-4f ? 1f : 0f;
        float tau = swing.StopTime > 1e-5f ? Mathf.Clamp(t / swing.StopTime, 0f, 1f) : 1f;
        float m0 = Mathf.Min(swing.ContactSpeed * swing.StopTime / swing.StopDistance, 3f);
        return swing.StopDistance / swing.FinishDistance * Hermite(tau, m0, 0f);
    }

    // The pose step i really reaches: a snap or soft finish stops short of its pose.
    Dictionary<string, float> Reached(int i, Swing swing)
    {
        if (swing != null && i == swing.FinishStep && swing.Style != FinishStyle.Normal && swing.FinishDistance > 1e-4f)
            return Blend(Steps[swing.Contact].Values, Steps[i].Values, swing.StopDistance / swing.FinishDistance, Steps[i].ShortTurn);
        return new Dictionary<string, float>(Steps[i].Values);
    }

    // The racket's speed (m/s) at this time: the faster of the moments just before and just
    // after (at a step the path turns a corner, which a chord across it would cut short).
    public float RacketSpeed(float time, bool ease = true)
    {
        const float h = 0.001f;
        Vector3 now = PoseRig.RacketAt(Sample(time, ease));
        float Over(float other) => Mathf.Abs(other - time) < 1e-5f ? 0f
            : PoseRig.RacketAt(Sample(other, ease)).DistanceTo(now) / Mathf.Abs(other - time);
        return Mathf.Max(Over(Mathf.Max(time - h, 0f)), Over(Mathf.Min(time + h, Length)));
    }

    // turnRacket: the racket turns the short way between the two (as always between a forehand and
    // a backhand), rather than each angle on its own: for blending two unrelated poses, such as the
    // NPC's own and its ready stance laid over it.
    public static Dictionary<string, float> Blend(Dictionary<string, float> a, Dictionary<string, float> b, float f, bool turnRacket = false)
    {
        var pose = new Dictionary<string, float>(a);
        foreach (var (key, to) in b)
        {
            if (!a.TryGetValue(key, out float from))
                pose[key] = to;
            else if (Wrapping.Contains(key))
                pose[key] = Mathf.Wrap(from + Mathf.Wrap(to - from, -180f, 180f) * f, -180f, 180f); // the short way round
            else
                pose[key] = Mathf.Lerp(from, to, f);
        }
        TurnFace(a, b, f, pose, turnRacket);
        return pose;
    }

    // Between a forehand and a backhand step the racket's angles are measured from different
    // holds (the face flips), so blending the numbers would twist the racket through poses no hand
    // makes, and flip it half way. Instead the racket turns the short way from the one step's
    // place to the other's, and that is put in the angles of the side in use at the moment. The
    // same for a move marked to (always: Step.Turn "short"), such as a serve's racket swinging
    // round under the ball, whose angles each moving on their own would take the wrist round the
    // long way.
    static void TurnFace(Dictionary<string, float> a, Dictionary<string, float> b, float f, Dictionary<string, float> pose, bool always = false)
    {
        if (!a.TryGetValue("racket.backhand", out float sideA) || !b.TryGetValue("racket.backhand", out float sideB)
            || (!always && (sideA < 0.5f) == (sideB < 0.5f)) || f <= 0f || f >= 1f)
            return;
        Basis from = RacketTurn(a, sideA < 0.5f), to = RacketTurn(b, sideB < 0.5f);
        Basis turned = from.Slerp(to, f);
        bool forehand = pose.GetValueOrDefault("racket.backhand") < 0.5f;
        float turn = pose.GetValueOrDefault("racket.turn");
        Vector3 angles = (Hold(forehand).Inverse() * new Basis(Vector3.Up, -Mathf.DegToRad(turn)) * turned)
            .Orthonormalized().GetEuler(EulerOrder.Yzx);
        pose["racket.open"] = AngleSide(forehand) * Mathf.RadToDeg(angles.Y);
        pose["racket.noseUp"] = -Mathf.RadToDeg(angles.Z);
        pose["racket.noseForward"] = AngleSide(forehand) * Mathf.RadToDeg(angles.X);
    }

    // The racket's angles mean the same on either side: "face open" (+) turns the hitting face up
    // and "nose forward" (+) takes the nose towards the table, forehand or backhand. The backhand
    // hold has the other face out, so about it these two turn the other way: their sign is
    // mirrored there (racket.open and racket.noseForward times this; nose up is the same).
    public static float AngleSide(bool forehand) => forehand ? 1f : -1f;

    // The racket's turn for these values (as PoseRig and the Pose Lab build it).
    static Basis Hold(bool forehand) => new Basis(Vector3.Up, Mathf.Pi) * Paddle.StandardHold(forehand);
    static Basis RacketTurn(Dictionary<string, float> p, bool forehand)
    {
        float R(string key) => Mathf.DegToRad(p.GetValueOrDefault(key));
        float side = AngleSide(forehand);
        return (new Basis(Vector3.Up, R("racket.turn")) * Hold(forehand)
                * new Basis(Vector3.Up, side * R("racket.open"))
                * new Basis(Vector3.Back, -R("racket.noseUp"))
                * new Basis(Vector3.Right, side * R("racket.noseForward"))).Orthonormalized();
    }

    // Turns that go all the way round (-180..180): 170 to -170 is 20 degrees, not 340. The
    // racket's turns too (the forearm's, the wrist's nose forward, the whole hand's): -129 and
    // 178 are the same racket 53 degrees apart, which taken the long way spun it nearly round.
    static readonly HashSet<string> Wrapping = new() { "hips.turn", "lfoot.turn", "rfoot.turn", "racket.open", "racket.noseForward", "racket.turn" };

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string PathOf(string name) => ProjectSettings.GlobalizePath(ResOf(name));
    public static string ResOf(string name) => $"{Folder}/{name}.json";

    public void Save()
    {
        ShapeHidden();
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(Folder));
        File.WriteAllText(PathOf(Name), JsonSerializer.Serialize(this, Json));
    }

    public static PoseSequence Load(string name)
    {
        // (GameData: from the project folder, or packed in the APK)
        string path = ResOf(name);
        if (!GameData.Exists(path))
            return null;
        var sequence = JsonSerializer.Deserialize<PoseSequence>(GameData.Read(path));
        if (sequence != null)
            sequence.Name = name;
        return sequence;
    }

    public static List<string> Saved()
    {
        return GameData.JsonNames(Folder);
    }
}
