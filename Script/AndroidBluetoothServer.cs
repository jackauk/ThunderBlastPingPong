using Godot;
using System.Collections.Concurrent;
using System.Collections.Generic;

// The Bluetooth server on an Android phone hosting the match (PhoneHost picks it on Android): the
// same game service (PhoneProtocol.Service) the PC offers, so the racket phone connects to this
// phone just as it would to the PC. The two phones must be paired first.
//
// Android's own Bluetooth (android.bluetooth, through Godot's JavaClassWrapper, no plugin):
// listenUsingRfcommWithServiceRecord, then accept on a Godot thread (Java calls need a thread
// Godot set up for them) and read the racket phone's bytes there. Needs the Bluetooth
// permissions (BLUETOOTH, BLUETOOTH_CONNECT on Android 12+: "Nearby devices") in the export.
public sealed class AndroidBluetoothServer : IPhoneLink
{
    volatile BluetoothServer.State now = BluetoothServer.State.Starting;
    volatile string problem = "", phone = "", where = "";
    public BluetoothServer.State Now => now;
    public string Problem => problem;
    public string Phone => phone;
    public string Where => where;
    public ConcurrentQueue<byte[]> Received { get; } = new();

    GodotObject javaWrapper, listener, socket, output;
    GodotThread thread;
    volatile bool stopping;
    readonly object sendLock = new();

    GodotObject Wrap(string className) => javaWrapper?.Call("wrap", className).AsGodotObject();

    // The last Java call threw (a closed socket's read / available / write): through the
    // JavaClassWrapper it does not fail, it returns 0 as if a byte had come, so it is asked.
    bool Threw() => javaWrapper?.Call("get_exception").AsGodotObject() != null;

    static string Text(Variant v, string otherwise) =>
        v.VariantType == Variant.Type.String && v.AsString() != "" ? v.AsString() : otherwise;

    public void Start()
    {
        javaWrapper = Engine.HasSingleton("JavaClassWrapper") ? Engine.GetSingleton("JavaClassWrapper") : null;
        GodotObject adapter = Wrap("android.bluetooth.BluetoothAdapter")?.Call("getDefaultAdapter").AsGodotObject();
        if (adapter == null)
        {
            Fail("this phone has no Bluetooth");
            return;
        }
        if (!adapter.Call("isEnabled").AsBool())
        {
            Fail("Bluetooth is off on this phone: turn it on");
            return;
        }
        where = $"on the racket phone pick \"{Text(adapter.Call("getName"), "this phone")}\" and Connect";
        GodotObject uuid = Wrap("java.util.UUID")?.Call("fromString", PhoneProtocol.Service.ToString()).AsGodotObject();
        foreach (string way in new[] { "listenUsingRfcommWithServiceRecord", "listenUsingInsecureRfcommWithServiceRecord" })
        {
            listener = adapter.Call(way, PhoneProtocol.ServiceName, uuid).AsGodotObject();
            if (listener != null)
                break;
        }
        if (listener == null)
        {
            Fail("Bluetooth could not start: allow \"Nearby devices\" for this app in the phone's settings");
            return;
        }
        thread = new GodotThread();
        thread.Start(Callable.From(Run));
    }

    void Fail(string why)
    {
        problem = why;
        now = BluetoothServer.State.NoBluetooth;
    }

    // On the Godot thread: wait for the racket phone, read it until it goes, wait again.
    void Run()
    {
        var chunk = new List<byte>(64);
        while (!stopping)
        {
            now = BluetoothServer.State.Waiting;
            Variant accepted = listener.Call("accept");
            GodotObject client = accepted.VariantType == Variant.Type.Object ? accepted.AsGodotObject() : null;
            if (client == null)
            {
                if (!stopping)
                    Fail("Bluetooth stopped listening");
                return; // PhoneHost starts it again
            }
            GodotObject device = client.Call("getRemoteDevice").AsGodotObject();
            phone = device == null ? "phone" : Text(device.Call("getName"), Text(device.Call("getAddress"), "phone"));
            GodotObject input = client.Call("getInputStream").AsGodotObject();
            lock (sendLock)
            {
                socket = client;
                output = client.Call("getOutputStream").AsGodotObject();
            }
            now = BluetoothServer.State.Connected;
            while (!stopping && input != null)
            {
                // A byte (waiting for it), then whatever else has already come.
                // (A closed socket's read throws, which comes back as 0: Threw tells it apart.)
                Variant b = input.Call("read");
                if (b.VariantType != Variant.Type.Int || b.AsInt32() < 0 || Threw())
                    break;
                chunk.Add((byte)b.AsInt32());
                Variant ready = input.Call("available");
                if (Threw())
                    break;
                int more = ready.VariantType == Variant.Type.Int ? ready.AsInt32() : 0;
                bool gone = false;
                for (int i = 0; i < more; i++)
                {
                    b = input.Call("read");
                    if (b.VariantType != Variant.Type.Int || b.AsInt32() < 0 || Threw())
                    {
                        gone = true;
                        break;
                    }
                    chunk.Add((byte)b.AsInt32());
                }
                if (gone)
                    break;
                Received.Enqueue(chunk.ToArray());
                chunk.Clear();
            }
            if (!stopping)
                problem = "the racket phone went away";
            lock (sendLock)
            {
                client.Call("close");
                socket = output = null;
            }
            Threw(); // (clears the exception)
            chunk.Clear();
            phone = "";
        }
    }

    public void Send(byte[] bytes)
    {
        // write(byte[], offset, count): Godot sees only the methods the stream's own class
        // declares, and write(byte[]) is inherited (calling it does nothing).
        lock (sendLock)
        {
            if (output == null)
                return;
            output.Call("write", bytes, 0, bytes.Length);
            // The racket phone is gone: its socket closed, so the read ends and the server waits again.
            if (Threw())
                socket?.Call("close");
        }
    }

    // Lets the racket phone go: its socket closed (the waiting read ends), the server waits again.
    public void Drop()
    {
        lock (sendLock)
            socket?.Call("close");
    }

    public void Dispose()
    {
        stopping = true;
        now = BluetoothServer.State.Stopped;
        listener?.Call("close"); // ends the waiting accept
        lock (sendLock)
            socket?.Call("close"); // ends the waiting read
        thread?.WaitToFinish();
        thread = null;
        listener = null;
    }
}
