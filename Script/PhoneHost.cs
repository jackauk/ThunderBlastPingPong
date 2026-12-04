using Godot;

// The match's side of the phone racket (the match adds it, on a PC or on an Android phone hosting
// the match): listens over Wi-Fi and Bluetooth at once (PhoneLinks: WifiPhoneServer, and
// BluetoothServer on Windows, AndroidBluetoothServer on a phone), turns the phone's motion
// into the player's racket (RemoteRacket), buzzes the phone when the player's racket meets the
// ball (Vibrate), sends it the score (Status), and shows how the link stands in a corner of the
// screen. When the racket phone goes (it disconnects, or goes quiet: closed, out of range) the
// match pauses with a message until it is back (it reconnects by itself), or until the screen
// is tapped to play on with the mouse / touch.
public partial class PhoneHost : Node
{
    static PhoneHost current;

    const float RetryAfter = 3f; // seconds between tries while Bluetooth cannot start
    const float QuietFor = 2.5f; // seconds without a byte from a connected phone: it is gone

    float quiet;                 // seconds since the connected phone last sent something
    bool pausedHere;             // the match paused by the racket phone going (and so resumed here)
    Label notice;
    float noticeFor;             // seconds left showing a passing notice (0: until it is cleared)

    IPhoneLink server;
    float retry;
    string logged = "";
    readonly PhoneProtocol.Reader reader = new();
    Label label;
    BluetoothServer.State shown = (BluetoothServer.State)(-1);
    string lastStatus = "";

    public override void _Ready()
    {
        current = this;
        ProcessMode = ProcessModeEnum.Always; // keeps listening while the match is paused
        var layer = new CanvasLayer { Layer = 6 };
        AddChild(layer);
        // Top right, clear of the score, the messages in the middle and the ball's readout.
        label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Right };
        label.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        label.OffsetLeft = -432f;
        label.OffsetRight = -12f;
        label.OffsetTop = 10f;
        label.AddThemeFontSizeOverride("font_size", 14);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 4);
        layer.AddChild(label);
        notice = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        notice.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        notice.AddThemeFontSizeOverride("font_size", 34);
        notice.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.35f));
        notice.AddThemeColorOverride("font_outline_color", Colors.Black);
        notice.AddThemeConstantOverride("outline_size", 10);
        layer.AddChild(notice);

        server = NewServer();
        if (server == null)
        {
            label.Text = "Phone racket: Bluetooth hosting needs Windows or Android";
            return;
        }
        server.Start();
    }

    static IPhoneLink NewServer() => new PhoneLinks(NewBluetooth);

    static IPhoneLink NewBluetooth() => OS.GetName() switch
    {
        "Windows" => new BluetoothServer(),
        "Android" => new AndroidBluetoothServer(),
        _ => null,
    };

    // How the link is doing, for the corner and the log: the phone's messages a second, the
    // longest gap between them, and the time there and back (a Ping answered by its Pong).
    const float PingEvery = 0.5f;
    float pingIn, logIn;
    readonly System.Collections.Generic.Queue<(ulong At, ulong Gap)> arrivals = new();
    ulong lastArrival;
    readonly System.Collections.Generic.Queue<float> roundTrips = new();

    static ulong NowUsec => Time.GetTicksUsec();

    void Arrived()
    {
        ulong now = NowUsec;
        arrivals.Enqueue((now, lastArrival == 0 ? 0 : now - lastArrival));
        lastArrival = now;
    }

    string LinkStats()
    {
        ulong now = NowUsec;
        while (arrivals.Count > 0 && now - arrivals.Peek().At > 3_000_000)
            arrivals.Dequeue();
        int lastTwo = 0;
        ulong gap = 0;
        foreach (var (at, g) in arrivals)
        {
            if (now - at <= 2_000_000)
                lastTwo++;
            gap = System.Math.Max(gap, g);
        }
        float trip = 0f;
        foreach (float t in roundTrips)
            trip += t;
        string tripText = roundTrips.Count == 0 ? "round trip -" : $"round trip {trip / roundTrips.Count:0} ms (one way ~{trip / roundTrips.Count / 2f:0})";
        return $"{server.Kind}: {lastTwo / 2f:0} msg/s, {tripText}, longest gap {gap / 1000f:0} ms";
    }

    public override void _ExitTree()
    {
        if (pausedHere && IsInsideTree())
            GetTree().Paused = false;
        server?.Dispose();
        RemoteRacket.Disconnected();
        RemoteRacket.Linked = false;
        if (current == this)
            current = null;
    }

    public override void _Process(double delta)
    {
        if (server == null)
            return;
        server.Tick(delta);
        quiet += (float)delta;
        while (server.Received.TryDequeue(out byte[] bytes))
        {
            reader.Add(bytes, bytes.Length);
            quiet = 0f;
        }
        // Connected but silent (the phone sends about 60 times a second): the link is dead
        // although Bluetooth has not said so yet (that can take many seconds).
        if (server.Now == BluetoothServer.State.Connected && shown == BluetoothServer.State.Connected && quiet > QuietFor)
        {
            quiet = 0f;
            server.Drop();
        }
        while (reader.Next(out PhoneProtocol.Type type, out byte[] payload))
        {
            if (type == PhoneProtocol.Type.Motion && payload.Length >= 25)
            {
                Arrived();
                RemoteRacket.Feed(PhoneProtocol.ReadMotion(payload), delta);
            }
            else if (type == PhoneProtocol.Type.Pong && payload.Length >= 4)
            {
                uint sent = System.BitConverter.ToUInt32(payload, 0);
                roundTrips.Enqueue((uint)Time.GetTicksMsec() - sent);
                while (roundTrips.Count > 6)
                    roundTrips.Dequeue();
            }
        }
        RemoteRacket.Tick();
        if (server.Now == BluetoothServer.State.Connected)
        {
            if ((pingIn -= (float)delta) <= 0f)
            {
                pingIn = PingEvery;
                Send(PhoneProtocol.PingFrame((uint)Time.GetTicksMsec()));
            }
            // In the log every few seconds, to compare the links.
            if ((logIn -= (float)delta) <= 0f)
            {
                logIn = 5f;
                GD.Print("RACKETLINK " + LinkStats());
            }
        }

        // Bluetooth off, or its permission not given yet: try again in a moment.
        if (server.Now == BluetoothServer.State.NoBluetooth && (retry += (float)delta) > RetryAfter)
        {
            retry = 0f;
            server.Dispose();
            server = NewServer();
            server.Start();
        }

        if (server.Now != shown && server.Now != BluetoothServer.State.Starting)
        {
            if (shown == BluetoothServer.State.Connected)
                RacketGone();
            shown = server.Now;
            string line = $"phone racket: {server.Now}{(server.Problem != "" ? " (" + server.Problem + ")" : "")}";
            if (line != logged)
                DebugOverlay.Log(logged = line);
            if (server.Now == BluetoothServer.State.Connected)
            {
                quiet = 0f;
                arrivals.Clear();
                roundTrips.Clear();
                lastArrival = 0;
                lastStatus = ""; // the score again for the new phone
                Send(PhoneProtocol.StatusFrame("Connected to the match: grip the phone as your racket and hold it still a moment"));
                RacketBack();
            }
        }
        label.Text = server.Now switch
        {
            BluetoothServer.State.NoBluetooth => $"Phone racket: {server.Problem}",
            BluetoothServer.State.Waiting => $"Racket phone: waiting. {server.Where}",
            BluetoothServer.State.Connected => RemoteRacket.Active
                ? $"Racket phone: {server.Phone}, connected over {server.Kind}\n{LinkStats()}\n{RemoteRacket.Describe()}"
                : $"Racket phone: {server.Phone}, connected over {server.Kind}, no motion yet",
            _ => "Phone racket: starting…",
        };
        if (noticeFor > 0f && (noticeFor -= (float)delta) <= 0f)
            notice.Visible = false;
    }

    // The racket phone has gone: the match waits for it.
    void RacketGone()
    {
        RemoteRacket.Disconnected();
        RemoteRacket.Linked = false;
        (GetParent() as Match)?.RefreshHint();
        if (!GetTree().Paused)
        {
            GetTree().Paused = true;
            pausedHere = true;
        }
        Notice($"Racket phone disconnected{(server.Problem != "" ? $" ({server.Problem})" : "")}\n\nPaused: open the app on the racket phone, it reconnects by itself.\nOr tap the screen to play on with the mouse / touch.", 0f);
    }

    // The racket phone is back: the match goes on.
    void RacketBack()
    {
        RemoteRacket.Linked = true;
        (GetParent() as Match)?.RefreshHint();
        if (pausedHere)
        {
            GetTree().Paused = false;
            pausedHere = false;
        }
        Notice($"Racket phone connected over {server.Kind}: {server.Phone}", 2.5f);
    }

    void Notice(string text, float seconds)
    {
        notice.Text = text;
        notice.Visible = true;
        noticeFor = seconds;
    }

    // A tap while paused for the racket phone: play on without it.
    public override void _Input(InputEvent e)
    {
        if (!pausedHere || e is not InputEventMouseButton { Pressed: true })
            return;
        GetTree().Paused = false;
        pausedHere = false;
        notice.Visible = false;
        GetViewport().SetInputAsHandled();
    }

    void Send(byte[] frame) => server?.Send(frame);

    // Buzzes the phone (when the player's racket meets the ball).
    public static void Vibrate(int ms, float strength)
    {
        if (current?.server?.Now == BluetoothServer.State.Connected)
            current.Send(PhoneProtocol.VibrateFrame(ms, strength));
    }

    // A line for the phone's screen (the score), sent when it changes.
    public static void Status(string text)
    {
        if (current == null || current.lastStatus == text || current.server?.Now != BluetoothServer.State.Connected)
            return;
        current.lastStatus = text;
        current.Send(PhoneProtocol.StatusFrame(text));
    }
}
