using Godot;
using System.Collections.Concurrent;
using System.Collections.Generic;

// The game's start on an Android phone: Host the match (this phone shows the table and the NPC,
// Main.tscn, and waits for a racket phone, PhoneHost) or Be the racket for a match hosted on a PC
// or on another phone.
//
// The last role starts by itself after a few seconds, and the racket connects by itself to the
// last host (and again when the link drops), so once set up nothing needs pressing: grip the
// phone as the racket (upright in a shakehand grip, the screen as the face towards the table) and
// play. The phone sends its gravity, gyroscope and accelerometer readings to the host about 60
// times a second (the host turns them into the racket, RemoteRacket: it centres itself when held
// still), buzzes when the racket meets the ball, and shows the score. The first time: pick the
// host among the phone's paired Bluetooth devices and press Connect.
//
// Bluetooth is Android's own (android.bluetooth, through Godot's JavaClassWrapper): an RFCOMM
// socket to the game's service on the host (PhoneProtocol.Service), so no plugin is needed. The
// app needs the Bluetooth permissions (BLUETOOTH, BLUETOOTH_CONNECT) and vibration in its
// Android export, and the two must be paired first.
public partial class PhoneController : Control
{
    const string SettingsFile = "user://phone_racket.cfg";

    GodotObject javaWrapper, adapter, socket, output, input;
    readonly List<(string Name, string Address, GodotObject Device, string Kind)> devices = new();

    Label status, score, readout;
    VBoxContainer deviceBox;
    readonly List<Button> deviceButtons = new();
    int picked = -1;                   // the host picked among the paired devices
    string shownDevices = "";
    Button connectButton, calibrateButton;

    // The page scrolls by dragging it (a finger, or the mouse); the buttons under a drag do not
    // count as pressed.
    ScrollContainer page;
    readonly List<BaseButton> tappables = new();
    bool pressing, dragging;
    Vector2 pressAt;
    float scrollAt;
    CheckButton swapAcross, swapUpDown, swapFlick, autoDepth;

    enum Link { Idle, Connecting, Connected, Failed }
    volatile Link link = Link.Idle;
    volatile string linkNote = "";
    GodotThread connectThread, readThread;
    volatile bool stopping;
    readonly ConcurrentQueue<(PhoneProtocol.Type Type, byte[] Payload)> received = new();
    int calibrateFrames;
    float lastBuzz;

    const float AutoStartAfter = 3f;   // seconds on the start screen before the last role starts
    const float ReconnectAfter = 4f;   // seconds between tries to reach the host
    string savedRole = "";
    float autoStart = -1f, reconnect;
    Label autoLabel;
    bool userStopped;                  // Disconnect pressed: no connecting by itself

    public override void _Ready()
    {
        DisplayServer.ScreenSetKeepOn(true);
        if (OS.HasFeature("mobile"))
            DisplayServer.ScreenSetOrientation(DisplayServer.ScreenOrientation.Portrait);
        // Laid out for a phone held upright (the project's 1280 x 720 is the match's, sideways).
        GetTree().Root.ContentScaleSize = new Vector2I(720, 1280);
        if (OS.GetName() == "Android")
            OS.RequestPermissions(); // Bluetooth (and the rest the export asks for), for both roles
        var cfg = new ConfigFile();
        if (cfg.Load(SettingsFile) == Error.Ok)
            savedRole = (string)cfg.GetValue("app", "role", "");
        BuildChooser();
        if (savedRole is "host" or "racket")
            autoStart = AutoStartAfter;
    }

    void SaveRole(string role)
    {
        var cfg = new ConfigFile();
        cfg.Load(SettingsFile);
        cfg.SetValue("app", "role", role);
        cfg.Save(SettingsFile);
    }

    // ---------------------------------------------------------------- start screen

    void BuildChooser()
    {
        var back = new ColorRect { Color = new Color(0.08f, 0.09f, 0.12f) };
        back.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(back);
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", 36);
        AddChild(margin);
        var column = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        column.AddThemeConstantOverride("separation", 26);
        margin.AddChild(column);

        column.AddChild(Text("THUNDER BLAST\nPING PONG", 54, new Color(1f, 0.82f, 0.3f)));
        column.AddChild(Text("Two phones: pair them in the phones' Bluetooth settings, then pick a role on each.", 26, new Color(0.7f, 0.73f, 0.8f)));
        column.AddChild(Big("HOST THE MATCH", HostMatch, 190f));
        column.AddChild(Text("This phone shows the table and the NPC. Lay it where you can see it; the racket phone plays you.", 24, new Color(0.7f, 0.73f, 0.8f)));
        column.AddChild(Big("BE THE RACKET", BeRacket, 190f));
        column.AddChild(Text("Grip this phone as your racket for a match hosted on another phone or on a PC.", 24, new Color(0.7f, 0.73f, 0.8f)));
        autoLabel = Text("", 28, new Color(1f, 0.82f, 0.3f));
        column.AddChild(autoLabel);
    }

    void HostMatch()
    {
        autoStart = -1f;
        SaveRole("host");
        GetTree().Root.ContentScaleSize = new Vector2I(1280, 720);
        GetTree().ChangeSceneToFile("res://Main.tscn");
    }

    void BeRacket()
    {
        autoStart = -1f;
        autoLabel = null;
        SaveRole("racket");
        foreach (Node child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }
        BuildUi();
        LoadSettings();
        // Wi-Fi first when the host is on the same network (its hotspot, or the same Wi-Fi):
        // found by itself; Bluetooth otherwise.
        wifi = new RacketWifi(received);
        wifi.Start();
        if (OS.GetName() != "Android")
        {
            status.Text = "This screen is the phone racket: it runs on an Android phone.";
            return;
        }
        javaWrapper = Engine.HasSingleton("JavaClassWrapper") ? Engine.GetSingleton("JavaClassWrapper") : null;
        if (javaWrapper == null)
        {
            status.Text = "Bluetooth is not reachable from this build (no JavaClassWrapper).";
            return;
        }
        adapter = Wrap("android.bluetooth.BluetoothAdapter")?.Call("getDefaultAdapter").AsGodotObject();
        if (adapter == null)
        {
            status.Text = "This phone has no Bluetooth.";
            return;
        }
        RefreshDevices();
        AutoConnect();
    }

    public override void _ExitTree()
    {
        wifi?.Dispose();
        Disconnect();
        SaveSettings();
    }

    GodotObject Wrap(string className) => javaWrapper?.Call("wrap", className).AsGodotObject();

    // A Java method without arguments whose name Godot's own objects already have (connect,
    // disconnect, get, set, call): calling it by name would call Godot's (connect a signal) and
    // stop the game, so it is called through Java's reflection. A Java exception comes back
    // empty, as from any call.
    public static Variant CallJava(GodotObject javaObject, string method)
    {
        GodotObject found = javaObject?.Call("getClass").AsGodotObject()
            ?.Call("getMethod", method, new Godot.Collections.Array()).AsGodotObject();
        return found == null ? default : found.Call("invoke", javaObject, new Godot.Collections.Array());
    }

    // ---------------------------------------------------------------- screen

    void BuildUi()
    {
        var back = new ColorRect { Color = new Color(0.08f, 0.09f, 0.12f) };
        back.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(back);
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", 28);
        AddChild(margin);
        page = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        margin.AddChild(page);
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 18);
        page.AddChild(column);

        column.AddChild(Text("PHONE RACKET", 44, new Color(1f, 0.82f, 0.3f)));
        status = Text("", 30, new Color(0.9f, 0.92f, 0.96f));
        column.AddChild(status);
        score = Text("", 40, new Color(0.55f, 0.9f, 1f));
        column.AddChild(score);

        column.AddChild(Text($"WI-FI (faster): on the host phone, set its Hotspot once in Settings: name {PhoneProtocol.HotspotName}<anything>, password {PhoneProtocol.HotspotPassword}, and switch it on. On this phone join that hotspot once in the Wi-Fi settings: Android joins it by itself after that, and the racket finds the match by itself.", 24, new Color(0.7f, 0.73f, 0.8f)));
        column.AddChild(Text("BLUETOOTH (no hotspot): tap the phone hosting the match (or the PC). Pair them in the Bluetooth settings first; after that it connects by itself.", 24, new Color(0.7f, 0.73f, 0.8f)));
        deviceBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        deviceBox.AddThemeConstantOverride("separation", 10);
        column.AddChild(deviceBox);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 16);
        row.AddChild(Big("Refresh", RefreshDevices, 90f));
        connectButton = Big("Connect", ToggleConnect, 90f);
        row.AddChild(connectButton);
        column.AddChild(row);

        column.AddChild(Text("Then just play, no buttons: grip the phone as your racket (like the handle and blade, the screen towards you; if you hold the screen towards the table, switch off \"I hold the screen towards me\" below) and hold it still a moment in your ready position: that is the middle, taken again after each point.", 24, new Color(0.7f, 0.73f, 0.8f)));
        column.AddChild(Text("Sweep your arm across to move the racket left / right; its height follows the coming ball by itself. The blade on the table turns as the phone does: open or close the face, turn it, tip its nose. Swing up through the ball for a drive, down for a cut: the faster, the harder. A gentle move blocks; held still, the ball goes by. If the racket moves too far or too little, set the speed below. The phone buzzes when you hit the ball.", 24, new Color(0.7f, 0.73f, 0.8f)));
        calibrateButton = Big("Centre now (not needed)", () => calibrateFrames = 3, 100f);
        column.AddChild(calibrateButton);
        gyroButton = Big("Calibrate gyroscope", ToggleGyroCalibration, 100f);
        column.AddChild(gyroButton);
        gyroNote = Text("", 24, new Color(1f, 0.85f, 0.4f));
        column.AddChild(gyroNote);

        swapAcross = Toggle("Swap left / right");
        swapUpDown = Toggle("I hold the screen towards me");
        swapUpDown.SetPressedNoSignal(true); // the usual grip: looking at the screen
        swapFlick = Toggle("Swap drive / cut swing");
        autoDepth = Toggle("Auto depth (in / out by itself)");
        column.AddChild(swapAcross);
        column.AddChild(swapUpDown);
        column.AddChild(swapFlick);
        column.AddChild(autoDepth);
        acrossGain = Speed("Left / right speed", column);
        depthGain = Speed("In / out speed", column);
        readout = Text("", 22, new Color(0.6f, 0.62f, 0.7f));
        column.AddChild(readout);
    }

    static Label Text(string text, int size, Color color)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    Button Big(string text, System.Action action, float height, int fontSize = 34)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(0f, height), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.Pressed += action;
        Tappable(button);
        return button;
    }

    CheckButton Toggle(string text)
    {
        var toggle = new CheckButton { Text = text, CustomMinimumSize = new Vector2(0f, 70f) };
        toggle.AddThemeFontSizeOverride("font_size", 28);
        toggle.Toggled += _ => SaveSettings();
        Tappable(toggle);
        return toggle;
    }

    // A button the page's drag holds off; it looks the same meanwhile.
    void Tappable(BaseButton button)
    {
        button.AddThemeStyleboxOverride("disabled", button.GetThemeStylebox("normal"));
        button.AddThemeColorOverride("font_disabled_color", button.GetThemeColor("font_color"));
        tappables.Add(button);
    }

    // ---------------------------------------------------------------- dragging the page

    public override void _Input(InputEvent e)
    {
        if (page == null)
            return;
        if (e is InputEventMouseButton click && click.ButtonIndex == MouseButton.Left)
        {
            if (click.Pressed)
            {
                pressing = true;
                dragging = false;
                pressAt = click.Position;
                scrollAt = page.ScrollVertical;
            }
            else
            {
                pressing = false;
                if (dragging)
                    CallDeferred(MethodName.EndDrag); // after the button has seen the release
            }
        }
        else if (e is InputEventMouseMotion move && pressing)
        {
            if (!dragging && Mathf.Abs(move.Position.Y - pressAt.Y) > 14f)
            {
                dragging = true;
                foreach (BaseButton button in tappables)
                    if (IsInstanceValid(button))
                        button.Disabled = true;
            }
            if (dragging)
            {
                page.ScrollVertical = (int)(scrollAt - (move.Position.Y - pressAt.Y));
                GetViewport().SetInputAsHandled();
            }
        }
        else if (e is InputEventScreenDrag && dragging)
            GetViewport().SetInputAsHandled(); // the page scrolls once, here
    }

    void EndDrag()
    {
        dragging = false;
        foreach (BaseButton button in tappables)
            if (IsInstanceValid(button))
                button.Disabled = false;
    }

    void LoadSettings()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SettingsFile) != Error.Ok)
            return;
        // (keys of their own: the switches of the old tilt control do not carry over)
        swapAcross.ButtonPressed = (bool)cfg.GetValue("racket", "swap_across_2", false);
        swapUpDown.ButtonPressed = (bool)cfg.GetValue("racket", "screen_towards_me", true);
        swapFlick.ButtonPressed = (bool)cfg.GetValue("racket", "swap_flick_2", false);
        autoDepth.ButtonPressed = (bool)cfg.GetValue("racket", "auto_depth", false);
        acrossGain.Value = (double)cfg.GetValue("racket", "across_speed", 1.0);
        depthGain.Value = (double)cfg.GetValue("racket", "depth_speed", 1.0);
        gyroBias = (Vector3)cfg.GetValue("racket", "gyro_bias", Vector3.Zero);
        gyroScale = (Vector3)cfg.GetValue("racket", "gyro_scale", Vector3.One);
        ShowGyroCalibration();
    }

    void SaveSettings()
    {
        if (swapAcross == null)
            return;
        var cfg = new ConfigFile();
        cfg.SetValue("racket", "swap_across_2", swapAcross.ButtonPressed);
        cfg.SetValue("racket", "screen_towards_me", swapUpDown.ButtonPressed);
        cfg.SetValue("racket", "swap_flick_2", swapFlick.ButtonPressed);
        cfg.SetValue("racket", "auto_depth", autoDepth.ButtonPressed);
        if (acrossGain != null)
        {
            cfg.SetValue("racket", "across_speed", acrossGain.Value);
            cfg.SetValue("racket", "depth_speed", depthGain.Value);
        }
        cfg.SetValue("racket", "last_device", lastDevice);
        cfg.SetValue("racket", "last_host", lastHost);
        cfg.SetValue("racket", "gyro_bias", gyroBias);
        cfg.SetValue("racket", "gyro_scale", gyroScale);
        cfg.SetValue("app", "role", "racket"); // this screen is the racket's
        cfg.Save(SettingsFile);
    }

    string lastDevice = "";

    // ---------------------------------------------------------------- Bluetooth

    // The phone's paired devices, the last one used picked.
    void RefreshDevices()
    {
        devices.Clear();
        foreach (Button button in deviceButtons)
        {
            tappables.Remove(button);
            button.QueueFree();
        }
        deviceButtons.Clear();
        picked = -1;
        shownDevices = "";
        if (adapter == null)
            return;
        if (!adapter.Call("isEnabled").AsBool())
        {
            status.Text = "Bluetooth is off: turn it on, then press Refresh.";
            return;
        }
        var cfg = new ConfigFile();
        if (cfg.Load(SettingsFile) == Error.Ok)
        {
            lastDevice = (string)cfg.GetValue("racket", "last_device", "");
            lastHost = (string)cfg.GetValue("racket", "last_host", lastDevice);
        }
        GodotObject bonded = adapter.Call("getBondedDevices").AsGodotObject();
        GodotObject it = bonded?.Call("iterator").AsGodotObject();
        if (it == null)
        {
            status.Text = "Cannot read the paired devices: allow the Bluetooth permission (Nearby devices) for this app, then press Refresh.";
            return;
        }
        while (it.Call("hasNext").AsBool())
        {
            GodotObject device = it.Call("next").AsGodotObject();
            if (device == null)
                continue;
            Variant named = device.Call("getName");
            string address = device.Call("getAddress").AsString();
            string name = named.VariantType == Variant.Type.String && named.AsString() != "" ? named.AsString() : address;
            devices.Add((name, address, device, Kind(device)));
        }
        // Phones and computers (a host) first, earphones and the like last.
        devices.Sort((a, b) => Rank(a.Kind).CompareTo(Rank(b.Kind)));
        for (int i = 0; i < devices.Count; i++)
        {
            int index = i;
            Button button = Big("", () => PickDevice(index), 104f, 30);
            button.Alignment = HorizontalAlignment.Left;
            deviceBox.AddChild(button);
            deviceButtons.Add(button);
            if (devices[i].Address == lastDevice)
                picked = i;
        }
        status.Text = devices.Count == 0
            ? "No paired devices: pair this phone with the host in the Bluetooth settings first."
            : "Tap the host to connect.";
        ShowDevices();
    }

    // What kind of device it is, from its Bluetooth class (phone, computer, audio...).
    static string Kind(GodotObject device)
    {
        GodotObject type = device.Call("getBluetoothClass").AsGodotObject();
        Variant major = type == null ? default : type.Call("getMajorDeviceClass");
        if (major.VariantType != Variant.Type.Int)
            return "";
        return major.AsInt32() switch
        {
            0x200 => "phone",
            0x100 => "computer",
            0x400 => "audio",
            0x500 => "input",
            0x700 => "watch",
            _ => "",
        };
    }

    static int Rank(string kind) => kind switch { "phone" => 0, "computer" => 0, "" => 1, _ => 2 };

    // The device buttons: name, kind, and how the link to it stands.
    void ShowDevices()
    {
        string state = $"{picked}|{link}|{deviceButtons.Count}";
        if (state == shownDevices)
            return;
        shownDevices = state;
        for (int i = 0; i < deviceButtons.Count; i++)
        {
            var d = devices[i];
            string note = i != picked ? "" : link switch
            {
                Link.Connected => "   CONNECTED",
                Link.Connecting => "   connecting\u2026",
                Link.Failed => "   not reached, trying again",
                _ => "   last used",
            };
            deviceButtons[i].Text = $"  {d.Name}{note}\n  {(d.Kind == "" ? "device" : d.Kind)}   {d.Address}";
            deviceButtons[i].Modulate = i == picked && link == Link.Connected ? new Color(0.6f, 1f, 0.65f)
                : i == picked ? new Color(1f, 0.9f, 0.55f)
                : Rank(d.Kind) == 2 ? new Color(1f, 1f, 1f, 0.55f)
                : Colors.White;
        }
    }

    // A device tapped: it is the host; connect to it (leaving another one if need be).
    void PickDevice(int index)
    {
        if (dragging)
            return;
        userStopped = false;
        triesOnPicked = 0;
        if (index == picked && link is Link.Connected or Link.Connecting)
            return;
        if (link is Link.Connected or Link.Connecting)
            Disconnect();
        picked = index;
        ConnectTo(index);
    }

    void ToggleConnect()
    {
        if (link is Link.Connected or Link.Connecting)
        {
            userStopped = true;
            Disconnect();
            return;
        }
        userStopped = false;
        if (picked < 0)
        {
            status.Text = "Tap the host in the list first.";
            return;
        }
        ConnectTo(picked);
    }

    // To the host picked in the list (the last one used is picked by itself), unless the player
    // stopped it.
    // Tried twice and not reached, the next phone or computer in the list is tried (the device
    // last tapped may not be the host: a tap while scrolling, a speaker); earphones, speakers and
    // the like are never tried by themselves.
    void AutoConnect()
    {
        if (userStopped || adapter == null || link is Link.Connected or Link.Connecting)
            return;
        var hosts = new System.Collections.Generic.List<int>();
        for (int i = 0; i < devices.Count; i++)
            if (Rank(devices[i].Kind) == 0)
                hosts.Add(i);
        if (picked >= 0 && !hosts.Contains(picked))
            hosts.Insert(0, picked);
        // The host last connected to first, and again between tries at the others (a short
        // drop finds it again soon).
        int good = devices.FindIndex(d => d.Address == lastHost);
        if (good >= 0 && hosts.Remove(good))
            hosts.Insert(0, good);
        if (hosts.Count == 0)
            return;
        int index = picked >= 0 ? picked : hosts[0];
        if (index != good && good >= 0 && triesOnPicked >= 1)
        {
            index = good;
            triesOnPicked = 0;
        }
        else if (triesOnPicked >= (index == good ? 2 : 1))
        {
            otherTry = otherTry % hosts.Count + 1;
            index = hosts.Count > 1 ? hosts[Mathf.Min(otherTry, hosts.Count - 1)] : hosts[0];
            if (otherTry >= hosts.Count - 1)
                otherTry = 0;
            triesOnPicked = 0;
        }
        triesOnPicked++;
        picked = index;
        ConnectTo(index);
    }

    int triesOnPicked; // tries in a row at the picked device without reaching it
    int otherTry;      // which of the other phones / computers was tried last
    string lastHost = "";           // the device last connected to (saved)
    volatile bool lastHostReached;  // connected just now: the picked device is saved as lastHost

    void ConnectTo(int index)
    {
        // A link that failed: its threads are done, cleared before the next.
        connectThread?.WaitToFinish();
        readThread?.WaitToFinish();
        connectThread = readThread = null;
        var device = devices[index];
        lastDevice = device.Address;
        SaveSettings();
        link = Link.Connecting;
        linkNote = $"Connecting to {device.Name}…";
        stopping = false;
        connectThread = new GodotThread();
        connectThread.Start(Callable.From(() => Connect(device.Device)));
    }

    // On its own thread: the socket's connect waits up to some seconds.
    void Connect(GodotObject device)
    {
        GodotObject reached = null;
        try
        {
            GodotObject uuid = Wrap("java.util.UUID")?.Call("fromString", PhoneProtocol.Service.ToString()).AsGodotObject();
            adapter?.Call("cancelDiscovery");
            foreach (string way in new[] { "createRfcommSocketToServiceRecord", "createInsecureRfcommSocketToServiceRecord" })
            {
                GodotObject trying = device?.Call(way, uuid).AsGodotObject();
                if (trying == null)
                    continue;
                socket = trying; // so Disconnect can stop the wait
                CallJava(trying, "connect"); // waits up to some seconds; fails quietly when the host is not there
                if (!stopping && trying.Call("isConnected").AsBool())
                {
                    reached = trying;
                    break;
                }
                trying.Call("close");
                if (stopping)
                    break;
            }
        }
        catch (System.Exception e)
        {
            GD.PushWarning($"phone racket: connecting failed: {e.Message}");
        }
        socket = reached;
        if (socket == null)
        {
            linkNote = "Could not connect: is the match running on the host (Host the match), and this phone paired with it?";
            link = Link.Failed;
            return;
        }
        output = socket.Call("getOutputStream").AsGodotObject();
        input = socket.Call("getInputStream").AsGodotObject();
        linkNote = "Connected";
        triesOnPicked = 0;
        lastHostReached = true;
        link = Link.Connected;
        readThread = new GodotThread();
        readThread.Start(Callable.From(Read));
    }

    // On its own thread: what the host sends, a byte at a time (its messages are a few bytes).
    void Read()
    {
        var reader = new PhoneProtocol.Reader();
        while (!stopping && link == Link.Connected)
        {
            // (A closed socket's read throws, which comes back as 0 through the JavaClassWrapper.)
            Variant b = input.Call("read");
            if (b.VariantType == Variant.Type.Nil || b.AsInt32() < 0 || Threw())
                break;
            reader.Add((byte)b.AsInt32());
            while (reader.Next(out PhoneProtocol.Type type, out byte[] payload))
                received.Enqueue((type, payload));
        }
        if (!stopping)
        {
            linkNote = "The host went away: connecting again…";
            link = Link.Failed;
            socket?.Call("close"); // let it go, so the next try starts clean
            Threw();
        }
    }

    // The last Java call threw (a closed socket's read / write): it does not fail through the
    // JavaClassWrapper, it returns 0, so it is asked.
    bool Threw() => javaWrapper?.Call("get_exception").AsGodotObject() != null;

    void Disconnect()
    {
        stopping = true;
        socket?.Call("close");
        socket = output = input = null;
        connectThread?.WaitToFinish();
        readThread?.WaitToFinish();
        connectThread = readThread = null;
        if (link != Link.Failed)
        {
            link = Link.Idle;
            linkNote = "Disconnected.";
        }
    }

    void Send(byte[] bytes)
    {
        if (wifi != null && wifi.Usable)
        {
            wifi.Send(bytes);
            return;
        }
        if (link != Link.Connected || output == null)
            return;
        // write(byte[], offset, count): Godot sees only the methods the stream's own class
        // declares, and write(byte[]) is inherited (calling it does nothing).
        output.Call("write", bytes, 0, bytes.Length);
        // The host is gone: the socket closed ends the read, which starts reconnecting.
        if (Threw())
            socket?.Call("close");
    }

    // ---------------------------------------------------------------- each frame

    public override void _Process(double delta)
    {
        if (autoStart > 0f && autoLabel != null)
        {
            autoStart -= (float)delta;
            autoLabel.Text = $"Starting as {(savedRole == "host" ? "the host" : "the racket")} in {Mathf.CeilToInt(autoStart)}…  (tap the other to change)";
            if (autoStart <= 0f)
            {
                if (savedRole == "host")
                    HostMatch();
                else
                    BeRacket();
                return;
            }
        }
        if (wifi != null)
        {
            wifi.Tick(delta);
            bool live = wifi.Live;
            if (live != wifiShown)
            {
                wifiShown = live;
                status.Text = live ? $"Connected over Wi-Fi to {wifi.HostName}"
                    : link == Link.Connected ? "Wi-Fi lost: connected over Bluetooth"
                    : "Wi-Fi lost: connecting over Bluetooth\u2026";
            }
        }
        if (javaWrapper != null)
            ProcessBluetooth(delta);
        while (received.TryDequeue(out var message))
        {
            if (message.Type == PhoneProtocol.Type.Vibrate && message.Payload.Length >= 3)
            {
                int ms = message.Payload[0] | (message.Payload[1] << 8);
                Input.VibrateHandheld(ms, message.Payload[2] / 255f);
                lastBuzz = 0.4f;
            }
            else if (message.Type == PhoneProtocol.Type.Status)
                score.Text = System.Text.Encoding.UTF8.GetString(message.Payload);
            else if (message.Type == PhoneProtocol.Type.Ping)
                Send(PhoneProtocol.Frame(PhoneProtocol.Type.Pong, message.Payload)); // straight back
        }
        if (score == null)
            return;
        lastBuzz = Mathf.Max(lastBuzz - (float)delta, 0f);
        calibrateButton.Modulate = lastBuzz > 0f ? new Color(1f, 0.85f, 0.4f) : Colors.White;
    }

    RacketWifi wifi;
    bool wifiShown;
    bool WifiLive => wifi != null && wifi.Live;

    void ProcessBluetooth(double delta)
    {
        if (link == Link.Failed && readThread != null)
        {
            readThread.WaitToFinish();
            readThread = null;
        }
        if (lastHostReached)
        {
            lastHostReached = false;
            if (picked >= 0)
            {
                lastHost = devices[picked].Address;
                SaveSettings();
            }
        }
        connectButton.Text = link is Link.Connected or Link.Connecting ? "Disconnect" : "Connect";
        ShowDevices();
        // Lost or never reached: try again by itself (not while Wi-Fi carries the racket).
        if ((link is Link.Failed or Link.Idle) && !userStopped && !WifiLive && (reconnect += (float)delta) > ReconnectAfter)
        {
            reconnect = 0f;
            AutoConnect();
        }
        if (linkNote != "")
        {
            if (!WifiLive)
                status.Text = linkNote;
            linkNote = "";
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (readout == null)
            return; // still on the start screen
        Vector3 gravity = Input.GetGravity(), rawGyro = Input.GetGyroscope(), accel = Input.GetAccelerometer();
        CalibrateGyro(rawGyro, gravity, (float)delta);
        // The gyroscope as calibrated: less its own offset, each axis scaled to count true.
        Vector3 gyro = (rawGyro - gyroBias) * gyroScale;
        Vector3 push = accel - gravity;
        float biggest = Mathf.Max(Mathf.Abs(rawGyro.X), Mathf.Max(Mathf.Abs(rawGyro.Y), Mathf.Abs(rawGyro.Z)));
        if (biggest > gyroPeak || (peakAge += (float)delta) > 3f)
        {
            gyroPeak = biggest;
            peakAge = 0f;
        }
        // The turn about the vertical, summed here tick by tick (the gyroscope's rate times the
        // tick), sent with the phone's time: the host's frames do not change it.
        if (gravity.LengthSquared() > 0.01f)
            turnSum += gyro.Dot(-gravity.Normalized()) * (float)delta;
        float at = (float)(Godot.Time.GetTicksUsec() / 1_000_000.0);
        readout.Text = $"gravity ({gravity.X:F1}, {gravity.Y:F1}, {gravity.Z:F1})   gyro ({gyro.X:F1}, {gyro.Y:F1}, {gyro.Z:F1}) rad/s   push ({push.X:F1}, {push.Y:F1}, {push.Z:F1}) m/s²"
            + $"\nfastest turn in the last seconds: {gyroPeak:F1} rad/s ({Mathf.RadToDeg(gyroPeak):0}°/s)";
        if (link != Link.Connected && !(wifi != null && wifi.Usable))
            return;
        var flags = PhoneProtocol.Flags.None;
        if (calibrateFrames > 0)
        {
            flags |= PhoneProtocol.Flags.Calibrate;
            calibrateFrames--;
        }
        if (swapAcross.ButtonPressed)
            flags |= PhoneProtocol.Flags.SwapAcross;
        if (swapUpDown.ButtonPressed)
            flags |= PhoneProtocol.Flags.SwapUpDown;
        if (swapFlick.ButtonPressed)
            flags |= PhoneProtocol.Flags.SwapFlick;
        if (autoDepth.ButtonPressed)
            flags |= PhoneProtocol.Flags.AutoDepth;
        Send(PhoneProtocol.MotionFrame(new PhoneProtocol.Motion(gravity, gyro, flags, accel, at, turnSum,
            (float)acrossGain.Value, (float)depthGain.Value, Input.GetMagnetometer())));
    }

    float turnSum; // radians turned about the vertical since the racket started

    // ---------------------------------------------------------------- gyroscope calibration

    // The gyroscope reads a little even lying still (its offset), and counts each axis's turns a
    // little over or under (its scale): summed over a game both turn the racket aside. Measured
    // once and saved: the offset lying still, the scale of each axis by one full turn (360°)
    // about it, back against a straight edge. The phone sends its readings so corrected.
    Vector3 gyroBias = Vector3.Zero, gyroScale = Vector3.One;
    Button gyroButton;
    Label gyroNote;
    float gyroPeak, peakAge;

    enum GyroStep { Off, Still, Turns }
    GyroStep gyroStep;
    Vector3 stillSum;
    int stillCount;
    float stillFor;
    int turnAxis = -1;               // the axis being turned about (0 x, 1 y, 2 z), -1 none yet
    float turned, quietFor;
    bool[] axisDone = new bool[3];
    Vector3 newScale = Vector3.One;

    const float StillRate = 0.08f;   // rad/s: slower counts as lying still
    const float FullTurn = Mathf.Tau;

    void ToggleGyroCalibration()
    {
        if (dragging)
            return;
        if (gyroStep != GyroStep.Off)
        {
            FinishGyroCalibration();
            return;
        }
        gyroStep = GyroStep.Still;
        stillSum = Vector3.Zero;
        stillCount = 0;
        stillFor = 0f;
        gyroButton.Text = "Finish calibration";
        gyroNote.Text = "1 / 2: lay the phone on the table and leave it still (3 seconds)\u2026";
    }

    void CalibrateGyro(Vector3 raw, Vector3 gravity, float delta)
    {
        if (gyroStep == GyroStep.Still)
        {
            // Moved: start again.
            if ((raw - (stillCount > 0 ? stillSum / stillCount : raw)).Length() > StillRate)
            {
                stillSum = Vector3.Zero;
                stillCount = 0;
                stillFor = 0f;
            }
            stillSum += raw;
            stillCount++;
            stillFor += delta;
            if (stillFor >= 3f)
            {
                gyroBias = stillSum / stillCount;
                gyroStep = GyroStep.Turns;
                turnAxis = -1;
                axisDone = new bool[3];
                newScale = gyroScale;
                gyroNote.Text = $"Offset measured ({gyroBias.X:+0.000;-0.000}, {gyroBias.Y:+0.000;-0.000}, {gyroBias.Z:+0.000;-0.000}) rad/s.\n"
                    + "2 / 2: put the phone against a straight edge (a book, the table's edge), turn it one full turn on the table back against the edge, then leave it still. Do it three ways: lying flat, standing on its long side, standing on its bottom. (Or tap Finish to keep only the offset.)";
            }
            return;
        }
        if (gyroStep != GyroStep.Turns || gravity.LengthSquared() < 25f)
            return;
        Vector3 rate = raw - gyroBias;
        Vector3 down = gravity.Normalized();
        // The axis standing up is the one being turned about.
        int axis = Mathf.Abs(down.X) > 0.9f ? 0 : Mathf.Abs(down.Y) > 0.9f ? 1 : Mathf.Abs(down.Z) > 0.9f ? 2 : -1;
        if (turnAxis < 0)
        {
            if (axis >= 0 && rate.Length() > 0.3f)
            {
                turnAxis = axis;
                turned = 0f;
                quietFor = 0f;
            }
            return;
        }
        turned += rate[turnAxis] * delta;
        quietFor = rate.Length() < StillRate * 2f ? quietFor + delta : 0f;
        if (quietFor < 0.5f)
            return;
        // Still again: the turn is over.
        string name = "XYZ"[turnAxis].ToString();
        float measured = Mathf.Abs(turned);
        if (measured > 0.8f * FullTurn && measured < 1.2f * FullTurn)
        {
            newScale[turnAxis] = FullTurn / measured;
            axisDone[turnAxis] = true;
            gyroScale = newScale;
            gyroNote.Text = $"{name}: it counted {Mathf.RadToDeg(measured):0}° for 360°, scaled by {newScale[turnAxis]:0.000}.  Done: {Done()}\n"
                + (axisDone[0] && axisDone[1] && axisDone[2] ? "All three: tap Finish." : "Next: turn it about another axis (lying flat, on its long side, on its bottom).");
        }
        else
            gyroNote.Text = $"{name}: {Mathf.RadToDeg(measured):0}° is not a full turn: turn it once round, back against the edge, and leave it still.  Done: {Done()}";
        turnAxis = -1;
    }

    string Done() => $"X {(axisDone[0] ? "yes" : "-")}  Y {(axisDone[1] ? "yes" : "-")}  Z {(axisDone[2] ? "yes" : "-")}";

    void FinishGyroCalibration()
    {
        gyroStep = GyroStep.Off;
        gyroButton.Text = "Calibrate gyroscope";
        SaveSettings();
        ShowGyroCalibration();
    }

    void ShowGyroCalibration()
    {
        if (gyroNote == null)
            return;
        gyroNote.Text = gyroBias == Vector3.Zero && gyroScale == Vector3.One
            ? "Gyroscope not calibrated yet."
            : $"Gyroscope calibrated: offset ({gyroBias.X:+0.000;-0.000}, {gyroBias.Y:+0.000;-0.000}, {gyroBias.Z:+0.000;-0.000}) rad/s, "
              + $"scale X {gyroScale.X:0.000}  Y {gyroScale.Y:0.000}  Z {gyroScale.Z:0.000}";
    }

    // How far the racket moves on the table for the phone's move: 1x as far, down to 0.25x, up to 2x.
    HSlider acrossGain, depthGain;

    HSlider Speed(string name, VBoxContainer column)
    {
        var title = Text("", 26, new Color(0.9f, 0.92f, 0.96f));
        var slider = new HSlider { MinValue = 0.25, MaxValue = 2.0, Step = 0.05, Value = 1.0, CustomMinimumSize = new Vector2(0f, 70f), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        slider.AddThemeIconOverride("grabber", MakeGrabber());
        slider.AddThemeIconOverride("grabber_highlight", MakeGrabber());
        void Show(double v) => title.Text = $"{name}: {v:0.00}x";
        slider.ValueChanged += v =>
        {
            Show(v);
            SaveSettings();
        };
        Show(1.0);
        column.AddChild(title);
        column.AddChild(slider);
        return slider;
    }

    // A grabber big enough for a thumb.
    static Texture2D MakeGrabber()
    {
        var image = Image.CreateEmpty(44, 44, false, Image.Format.Rgba8);
        for (int y = 0; y < 44; y++)
            for (int x = 0; x < 44; x++)
                if ((x - 21.5f) * (x - 21.5f) + (y - 21.5f) * (y - 21.5f) <= 21f * 21f)
                    image.SetPixel(x, y, new Color(1f, 0.82f, 0.3f));
        return ImageTexture.CreateFromImage(image);
    }
}
