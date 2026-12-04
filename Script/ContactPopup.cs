using Godot;
using System.Collections.Generic;

// The contact on the blade (Pose Lab: shown when a step is set as the one meeting the ball, and
// from "Contact on the blade…"), everything about the contact in one place:
//  - left: the racket drawn face on, its red rubber towards you as the ball sees it (zoom with
//    the wheel or - / +); the ball's first touch (the green ring, drag it to move the ball on
//    the face) and, for each touch style, where the ball leaves the rubber (its dot, drag it);
//    under it the time on the blade, from the smash (shortest) to the most spin with the least
//    force (longest): drag on it to set the picked style's time;
//  - right: what the contact makes of the ball, the touch styles of the hidden step (the NPC
//    plays one at random, the same finish after each), and the swing the other player sees
//    (spin, finish, brush, the ball lock).
// The Pose Lab does the work (PoseLabBladeTouch) through the callbacks.
public partial class ContactPopup : Window
{
    // The time scale's ends (PoseSequence.DwellMs).
    public const float SmashDwellMs = PoseSequence.SmashDwellMs;
    public const float SpinDwellMs = PoseSequence.SpinDwellMs;

    // One touch style as shown: its name, where the ball leaves the face, its time on the blade,
    // what it makes of the ball, and what cannot be (or null).
    public record TouchView(string Words, PoseSequence.Ending Ending, Vector2 End, float Ms, string Result, string Warning);

    // What the popup shows. First and Last are on the face (paddle space: x across, y along the
    // blade, metres); Side the face the ball is on (+1 the paddle's +Z rubber, -1 the other);
    // Last and DwellMs (the swing as made) only once the contact has a move into it and a finish.
    public record BladeTouch(int Step, Vector2 First, Vector2? Last, float Side, float DwellMs, string Result, string Note,
                             List<TouchView> Touches, int Picked);

    // The Pose Lab's side.
    public System.Action<Vector2> FirstMoved, EndMoved;
    public System.Action<float> TimeSet;
    public System.Action<int> TouchPicked;
    public System.Action<PoseSequence.Ending> TouchAdded;
    public System.Action TouchRemoved, TouchReset, EditEnded;

    // Where the Pose Lab puts its contact card (Result) and the swing's controls (Swing).
    public VBoxContainer Result { get; private set; }
    public VBoxContainer Swing { get; private set; }

    static readonly Color Back = new(0.1f, 0.11f, 0.13f);
    static readonly Color Text = new(0.88f, 0.9f, 0.95f);
    static readonly Color Dim = new(0.62f, 0.65f, 0.72f);
    static readonly Color HeadColor = new(1f, 0.82f, 0.45f);
    internal static readonly Color FirstColor = new(0.35f, 1f, 0.5f);
    internal static readonly Color LastColor = new(1f, 0.85f, 0.25f);
    internal static readonly Color SmashColor = new(0.55f, 0.8f, 1f);  // as the contact card: no spin
    internal static readonly Color SpinColor = new(1f, 0.55f, 0.2f);   // heavy spin

    // Each style in its own colour.
    public static Color ColorOf(PoseSequence.Ending e) => e switch
    {
        PoseSequence.Ending.MaxSpin => new Color(1f, 0.5f, 0.15f),
        PoseSequence.Ending.LightSpin => new Color(1f, 0.88f, 0.35f),
        PoseSequence.Ending.Topspin => new Color(1f, 0.45f, 0.6f),
        PoseSequence.Ending.Backspin => new Color(0.4f, 0.72f, 1f),
        PoseSequence.Ending.SideLeft => new Color(0.45f, 0.95f, 0.55f),
        PoseSequence.Ending.SideRight => new Color(0.85f, 0.55f, 1f),
        _ => new Color(0.85f, 0.87f, 0.9f),
    };

    Label heading, touchInfo, note;
    BladeCanvas canvas;
    DwellBar bar;
    ItemList touchList;
    OptionButton stylePicker;
    SpinBox timeBox;
    Button removeButton, resetButton;
    bool placed, syncing;

    public override void _Ready()
    {
        Title = "Contact on the blade";
        Size = new Vector2I(940, 660);
        MinSize = new Vector2I(760, 520);
        Visible = false;
        Exclusive = false;
        Transient = true;
        CloseRequested += Hide;
        ProcessMode = ProcessModeEnum.Always; // the game is frozen behind the Pose Lab

        var panel = new Panel();
        panel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = Back });
        AddChild(panel);
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", 10);
        AddChild(margin);
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 12);
        margin.AddChild(columns);

        // Left: the blade and the time.
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(430f, 0f) };
        left.AddThemeConstantOverride("separation", 6);
        columns.AddChild(left);
        heading = Label("", 15, HeadColor);
        left.AddChild(heading);
        canvas = new BladeCanvas { Popup = this, SizeFlagsVertical = Control.SizeFlags.ExpandFill, ClipContents = true };
        left.AddChild(canvas);
        var zoomRow = new HBoxContainer();
        zoomRow.AddChild(SmallButton("−", () => canvas.ZoomBy(1f / 1.4f)));
        zoomRow.AddChild(SmallButton("+", () => canvas.ZoomBy(1.4f)));
        zoomRow.AddChild(SmallButton("whole racket", () => canvas.ZoomBy(0f)));
        var hint = Label("Drag the green ring: where the ball first touches. Drag a coloured dot: where it leaves.", 11, Dim);
        zoomRow.AddChild(hint);
        left.AddChild(zoomRow);
        bar = new DwellBar { Popup = this, CustomMinimumSize = new Vector2(0f, 84f) };
        left.AddChild(bar);

        // Right: the result, the touch styles, the swing.
        var scroll = new ScrollContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        columns.AddChild(scroll);
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(right);

        Result = new VBoxContainer();
        right.AddChild(Result);

        right.AddChild(Label("TOUCH STYLES  (the hidden step: the NPC plays one at random, the same finish after each)", 13, HeadColor));
        touchList = new ItemList { CustomMinimumSize = new Vector2(0f, 118f), SameColumnWidth = true };
        touchList.AddThemeFontSizeOverride("font_size", 12);
        touchList.ItemSelected += i =>
        {
            if (!syncing)
                TouchPicked?.Invoke((int)i);
        };
        right.AddChild(touchList);
        var addRow = new HBoxContainer();
        stylePicker = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        stylePicker.AddThemeFontSizeOverride("font_size", 12);
        foreach (PoseSequence.Ending e in PoseSequence.AllEndings)
            stylePicker.AddItem(PoseSequence.WordsOf(e));
        addRow.AddChild(stylePicker);
        addRow.AddChild(SmallButton("Add", () => TouchAdded?.Invoke(PoseSequence.AllEndings[stylePicker.Selected])));
        removeButton = SmallButton("Remove", () => TouchRemoved?.Invoke());
        addRow.AddChild(removeButton);
        resetButton = SmallButton("Reset", () => TouchReset?.Invoke());
        resetButton.TooltipText = "back to where and how long its style makes it, with the swing's speed";
        addRow.AddChild(resetButton);
        right.AddChild(addRow);
        var timeRow = new HBoxContainer();
        timeRow.AddChild(Label("Time on the blade (ms)", 12, Text));
        timeBox = new SpinBox { MinValue = SmashDwellMs, MaxValue = SpinDwellMs, Step = 0.05, CustomMinimumSize = new Vector2(96f, 0f) };
        timeBox.ValueChanged += v =>
        {
            if (syncing)
                return;
            TimeSet?.Invoke((float)v);
            EditEnded?.Invoke();
        };
        timeRow.AddChild(timeBox);
        right.AddChild(timeRow);
        touchInfo = Label("", 12, Text);
        right.AddChild(touchInfo);

        right.AddChild(Label("THE SWING  (what the other player sees)", 13, HeadColor));
        Swing = new VBoxContainer();
        right.AddChild(Swing);
        note = Label("", 12, Dim);
        right.AddChild(note);
        var close = new Button { Text = "Close", SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd };
        close.Pressed += Hide;
        right.AddChild(close);
    }

    static Label Label(string text, int size, Color color)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    static Button SmallButton(string text, System.Action action)
    {
        var button = new Button { Text = text };
        button.AddThemeFontSizeOverride("font_size", 12);
        button.Pressed += action;
        return button;
    }

    // Shows this contact, opening the popup if asked (else only refreshing it while it is open).
    public void Show(BladeTouch touch, bool open)
    {
        if (!open && !Visible)
            return;
        heading.Text = touch == null ? "No step meets the ball yet" : $"Step {touch.Step + 1}: the ball on the red rubber";
        canvas.Touch = touch;
        canvas.QueueRedraw();
        bar.Touch = touch;
        bar.QueueRedraw();

        syncing = true;
        List<TouchView> views = touch?.Touches ?? new List<TouchView>();
        touchList.Clear();
        foreach (TouchView v in views)
        {
            int i = touchList.AddItem($"●  {v.Words}   {v.Ms:F1} ms{(v.Warning != null ? "   ⚠" : "")}");
            touchList.SetItemCustomFgColor(i, ColorOf(v.Ending));
        }
        TouchView picked = touch != null && touch.Picked >= 0 && touch.Picked < views.Count ? views[touch.Picked] : null;
        if (picked != null)
            touchList.Select(touch.Picked);
        timeBox.Editable = picked != null;
        if (picked != null)
            timeBox.Value = picked.Ms;
        syncing = false;
        removeButton.Disabled = resetButton.Disabled = picked == null;
        touchInfo.Text = picked == null
            ? (touch?.Last != null ? "No touch styles yet: pick one above and Add." : "")
            : $"{picked.Words.ToUpper()}: {picked.Result}" + (picked.Warning != null ? $"\n⚠ {picked.Warning}" : "");
        note.Text = (touch?.Result is { Length: > 0 } r ? r + "\n" : "") + (touch?.Note ?? "Tick \"the picked step meets the ball\" on the step where the racket meets it.");
        if (open && !Visible)
        {
            if (!placed)
            {
                Position = new Vector2I(12, 30);
                placed = true;
            }
            Show();
        }
    }

    // The racket face on, from the ball's side: the handle down, the red rubber, the touch.
    partial class BladeCanvas : Control
    {
        public ContactPopup Popup;
        public BladeTouch Touch;
        float zoom = 2.5f;
        enum Drag { None, First, End }
        Drag dragging;

        // The view: zoomed on the first touch, or the whole racket at 1.
        const float Top = 0.095f, Bottom = -0.176f, Half = 0.095f;
        float Fit => Mathf.Min(Size.X / (2f * Half + 0.02f), Size.Y / (Top - Bottom + 0.02f));
        float Scale => Fit * zoom;
        Vector2 ViewCentre => zoom <= 1.01f || Touch == null ? new Vector2(0f, (Top + Bottom) * 0.5f) : Touch.First;
        float Mirror => Touch == null || Touch.Side >= 0f ? 1f : -1f; // seen from the +Z side, +X is to the right
        Vector2 Map(Vector2 p) => Size * 0.5f + new Vector2(Mirror * (p.X - ViewCentre.X), -(p.Y - ViewCentre.Y)) * Scale;
        Vector2 Unmap(Vector2 q) => ViewCentre + new Vector2((q.X - Size.X * 0.5f) / (Mirror * Scale), -(q.Y - Size.Y * 0.5f) / Scale);

        public void ZoomBy(float factor)
        {
            zoom = factor <= 0f ? 1f : Mathf.Clamp(zoom * factor, 1f, 10f);
            QueueRedraw();
        }

        public override void _GuiInput(InputEvent e)
        {
            if (Touch == null)
                return;
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true })
                ZoomBy(1.2f);
            else if (e is InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true })
                ZoomBy(1f / 1.2f);
            else if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
            {
                if (click.Pressed)
                {
                    List<TouchView> touches = Touch.Touches;
                    int near = -1;
                    for (int i = 0; i < touches.Count; i++)
                        if (Map(touches[i].End).DistanceTo(click.Position) < 12f && (near < 0 || i == Touch.Picked))
                            near = i;
                    if (Map(Touch.First).DistanceTo(click.Position) < 14f && near != Touch.Picked)
                        dragging = Drag.First;
                    else if (near >= 0)
                    {
                        if (near != Touch.Picked)
                            Popup.TouchPicked?.Invoke(near);
                        dragging = Drag.End;
                    }
                    else if (Touch.Picked >= 0)
                    {
                        dragging = Drag.End; // a click on the face puts the picked style's end there
                        Popup.EndMoved?.Invoke(Unmap(click.Position));
                    }
                }
                else if (dragging != Drag.None)
                {
                    dragging = Drag.None;
                    Popup.EditEnded?.Invoke();
                }
            }
            else if (e is InputEventMouseMotion motion && dragging != Drag.None)
            {
                if (dragging == Drag.First)
                    Popup.FirstMoved?.Invoke(Unmap(motion.Position));
                else
                    Popup.EndMoved?.Invoke(Unmap(motion.Position));
            }
            else
                return;
            AcceptEvent();
        }

        public override void _Draw()
        {
            if (Size.X < 10f || Size.Y < 10f)
                return;
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.07f, 0.075f, 0.09f));
            Vector2[] MapAll(Vector2[] ps)
            {
                var r = new Vector2[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                    r[i] = Map(ps[i]);
                return r;
            }
            DrawColoredPolygon(MapAll(BladeShape.BladeFace), new Color(0.85f, 0.65f, 0.5f));
            DrawColoredPolygon(MapAll(BladeShape.HandleFace()), new Color(0.55f, 0.38f, 0.24f));
            Vector2[] face = MapAll(BladeShape.RubberFace);
            DrawColoredPolygon(face, new Color(0.72f, 0.04f, 0.04f));
            var closed = new Vector2[face.Length + 1];
            face.CopyTo(closed, 0);
            closed[^1] = face[0];
            DrawPolyline(closed, new Color(0.45f, 0.02f, 0.02f), 2f, true);
            // The middle of the blade, faint.
            Vector2 middle = Map(new Vector2(0f, 0.012f));
            DrawLine(middle - new Vector2(6f, 0f), middle + new Vector2(6f, 0f), new Color(1f, 1f, 1f, 0.3f), 1f);
            DrawLine(middle - new Vector2(0f, 6f), middle + new Vector2(0f, 6f), new Color(1f, 1f, 1f, 0.3f), 1f);
            // A centimetre, for scale.
            Vector2 at = new(10f, Size.Y - 12f);
            float cm = Scale * 0.01f;
            DrawLine(at, at + new Vector2(cm, 0f), Colors.White, 2f);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(cm + 6f, 4f), "1 cm", HorizontalAlignment.Left, -1, 11, Dim);

            Font font = ThemeDB.FallbackFont;
            if (Touch == null)
                return;
            Vector2 first = Map(Touch.First);
            // The ball's size, round where it first touches.
            DrawArc(first, Ball.Radius * Scale, 0f, Mathf.Tau, 64, new Color(1f, 1f, 1f, 0.3f), 1.5f, true);

            List<TouchView> touches = Touch.Touches ?? new List<TouchView>();
            if (touches.Count == 0 && Touch.Last is Vector2 lastOnFace)
            {
                Vector2 last = Map(lastOnFace);
                Path(first, last, LastColor, true);
                Tag(font, last, "leaves (the swing as made)", LastColor, first, 13);
            }
            // The others first, the picked one on top.
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < touches.Count; i++)
                {
                    bool picked = i == Touch.Picked;
                    if (picked != (pass == 1))
                        continue;
                    Vector2 end = Map(touches[i].End);
                    Color c = ColorOf(touches[i].Ending);
                    Path(first, end, picked ? c : new Color(c, 0.55f), picked);
                    Tag(font, end, picked ? touches[i].Words : PoseSequence.IdOf(touches[i].Ending), picked ? c : new Color(c, 0.7f), first, picked ? 13 : 11);
                }
            Ring(first);
            Tag(font, first, "first touch", FirstColor, first + Vector2.Up, 13);
        }

        // Dotted from the first touch to where it leaves (a dot), an arrowhead before it.
        void Path(Vector2 first, Vector2 last, Color color, bool strong)
        {
            float length = first.DistanceTo(last);
            if (length > 3f)
            {
                Vector2 dir = (last - first) / length;
                for (float d = 10f; d < length - 12f; d += 7f)
                    DrawCircle(first + dir * d, strong ? 2.2f : 1.6f, color);
                if (strong && length > 26f)
                {
                    Vector2 across = new(-dir.Y, dir.X), tip = last - dir * 8f;
                    DrawColoredPolygon(new[] { tip, tip - dir * 10f + across * 5f, tip - dir * 10f - across * 5f }, color);
                }
            }
            DrawCircle(last, strong ? 7.5f : 5.5f, new Color(0f, 0f, 0f, 0.85f));
            DrawCircle(last, strong ? 6f : 4f, color);
        }

        // The first touch as a ring, so a dot where the ball leaves still shows inside it.
        void Ring(Vector2 at)
        {
            DrawArc(at, 10f, 0f, Mathf.Tau, 32, new Color(0f, 0f, 0f, 0.85f), 5f, true);
            DrawArc(at, 10f, 0f, Mathf.Tau, 32, FirstColor, 2.5f, true);
        }

        // A label by a point, on the side away from the other point, kept in the view.
        void Tag(Font font, Vector2 at, string text, Color color, Vector2 other, int size)
        {
            Vector2 away = (at - other).LengthSquared() > 1f ? (at - other).Normalized() : Vector2.Up;
            float width = font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
            Vector2 pos = at + away * 15f + new Vector2(away.X < -0.3f ? -width : away.X > 0.3f ? 0f : -width * 0.5f, away.Y > 0.3f ? size : 0f);
            pos.X = Mathf.Clamp(pos.X, 2f, Mathf.Max(Size.X - width - 2f, 2f));
            pos.Y = Mathf.Clamp(pos.Y, size + 2f, Mathf.Max(Size.Y - 4f, size + 2f));
            DrawStringOutline(font, pos, text, HorizontalAlignment.Left, -1, size, 5, new Color(0f, 0f, 0f, 0.85f));
            DrawString(font, pos, text, HorizontalAlignment.Left, -1, size, color);
        }
    }

    // How long the ball stays on the blade, on the scale from the smash to the most spin: each
    // touch style's (drag on it to set the picked one's), or the swing as made without any.
    partial class DwellBar : Control
    {
        public ContactPopup Popup;
        public BladeTouch Touch;
        bool dragging;

        const float Left = 6f, Y = 30f, H = 14f;
        float Right => Size.X - 6f;
        float X(float ms) => Mathf.Lerp(Left, Right, Mathf.Clamp((ms - SmashDwellMs) / (SpinDwellMs - SmashDwellMs), 0f, 1f));
        float Ms(float x) => Mathf.Lerp(SmashDwellMs, SpinDwellMs, Mathf.Clamp((x - Left) / Mathf.Max(Right - Left, 1f), 0f, 1f));

        public override void _GuiInput(InputEvent e)
        {
            if (Touch == null || Touch.Picked < 0)
                return;
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
            {
                dragging = click.Pressed;
                if (click.Pressed)
                    Popup.TimeSet?.Invoke(Ms(click.Position.X));
                else
                    Popup.EditEnded?.Invoke();
                AcceptEvent();
            }
            else if (e is InputEventMouseMotion motion && dragging)
            {
                Popup.TimeSet?.Invoke(Ms(motion.Position.X));
                AcceptEvent();
            }
        }

        public override void _Draw()
        {
            if (Size.X < 200f)
                return; // not laid out yet
            Font font = ThemeDB.FallbackFont;
            DrawPolygon(new[] { new Vector2(Left, Y), new Vector2(Right, Y), new Vector2(Right, Y + H), new Vector2(Left, Y + H) },
                new[] { SmashColor, SpinColor, SpinColor, SmashColor });
            DrawString(font, new Vector2(Left, Y + H + 30f), "SMASH  (shortest: all force)", HorizontalAlignment.Left, -1, 12, SmashColor);
            string spin = "MAX SPIN, less force  (longest)";
            DrawString(font, new Vector2(Right - font.GetStringSize(spin, HorizontalAlignment.Left, -1, 12).X, Y + H + 30f), spin, HorizontalAlignment.Left, -1, 12, SpinColor);
            DrawString(font, new Vector2(Left, Y + H + 44f), $"{SmashDwellMs:F1} ms", HorizontalAlignment.Left, -1, 11, Dim);
            string end = $"{SpinDwellMs:F1} ms";
            DrawString(font, new Vector2(Right - font.GetStringSize(end, HorizontalAlignment.Left, -1, 11).X, Y + H + 44f), end, HorizontalAlignment.Left, -1, 11, Dim);

            List<TouchView> touches = Touch?.Touches ?? new List<TouchView>();
            if (touches.Count == 0)
            {
                if (Touch == null || float.IsNaN(Touch.DwellMs))
                {
                    DrawString(font, new Vector2(Left, Y - 8f), "time on the blade: needs the move into the contact and a finish", HorizontalAlignment.Left, -1, 12, Dim);
                    return;
                }
                Marker(font, X(Touch.DwellMs), Colors.White, $"the swing as made: {Touch.DwellMs:F1} ms");
                return;
            }
            // The others as ticks, the picked one as the marker to drag.
            for (int i = 0; i < touches.Count; i++)
                if (i != Touch.Picked)
                    DrawLine(new Vector2(X(touches[i].Ms), Y - 2f), new Vector2(X(touches[i].Ms), Y + H + 4f), ColorOf(touches[i].Ending), 2f);
            if (Touch.Picked >= 0 && Touch.Picked < touches.Count)
            {
                TouchView p = touches[Touch.Picked];
                Marker(font, X(p.Ms), ColorOf(p.Ending), $"{p.Words}: {p.Ms:F1} ms on the blade  (drag)");
            }
        }

        void Marker(Font font, float x, Color color, string text)
        {
            DrawColoredPolygon(new[] { new Vector2(x, Y + 3f), new Vector2(x - 9f, Y - 11f), new Vector2(x + 9f, Y - 11f) }, color);
            DrawLine(new Vector2(x, Y), new Vector2(x, Y + H), color, 3f);
            float tw = font.GetStringSize(text, HorizontalAlignment.Left, -1, 13).X;
            float tx = Mathf.Clamp(x - tw * 0.5f, Left, Mathf.Max(Right - tw, Left));
            DrawStringOutline(font, new Vector2(tx, Y - 14f), text, HorizontalAlignment.Left, -1, 13, 4, Back);
            DrawString(font, new Vector2(tx, Y - 14f), text, HorizontalAlignment.Left, -1, 13, color.Lightened(0.15f));
        }
    }
}
