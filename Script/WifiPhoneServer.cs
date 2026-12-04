using Godot;
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// The match's Wi-Fi end of the link to the racket phone (PhoneLinks runs it beside Bluetooth):
// the two on the same Wi-Fi, or the racket phone on this phone's hotspot. Each message is a UDP
// packet (PhoneProtocol.GamePort): one lost is skipped, not waited for, so a late packet never
// holds up the newer ones behind it, as on Bluetooth's stream.
// The racket phone finds this host by itself: the host announces itself to the local networks
// each second (PhoneProtocol.DiscoveryPort), and answers a phone that asks. The phone that sends
// is the racket; one at a time (another takes over once the first has gone quiet).
public sealed class WifiPhoneServer : IPhoneLink
{
    volatile BluetoothServer.State now = BluetoothServer.State.Starting;
    volatile string problem = "", phone = "";
    public BluetoothServer.State Now => now;
    public string Problem => problem;
    public string Phone => phone;
    public string Where =>
        $"switch on this phone's Hotspot (named {PhoneProtocol.HotspotName}\u2026, password {PhoneProtocol.HotspotPassword}), or both on the same Wi-Fi: the racket finds the match by itself";
    public string Kind => "Wi-Fi";
    public ConcurrentQueue<byte[]> Received { get; } = new();

    UdpClient game, discovery;
    Thread gameThread, discoveryThread;
    volatile bool stopping;
    volatile IPEndPoint client;
    long clientHeard;            // System.Environment.TickCount64 of the client's last packet
    readonly object sendLock = new();
    float announce;
    System.Collections.Generic.List<IPAddress> broadcasts = new();
    float broadcastsAge = 99f;
    string myName = "";

    static long NowMs => System.Environment.TickCount64;

    public void Start()
    {
        myName = PhoneProtocol.DeviceName();
        try
        {
            game = new UdpClient(new IPEndPoint(IPAddress.Any, PhoneProtocol.GamePort));
            discovery = new UdpClient { EnableBroadcast = true };
            discovery.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            discovery.Client.Bind(new IPEndPoint(IPAddress.Any, PhoneProtocol.DiscoveryPort));
        }
        catch (Exception e)
        {
            problem = $"Wi-Fi could not start ({e.Message})";
            now = BluetoothServer.State.NoBluetooth;
            return;
        }
        now = BluetoothServer.State.Waiting;
        gameThread = new Thread(ReadGame) { IsBackground = true, Name = "wifi racket" };
        gameThread.Start();
        discoveryThread = new Thread(ReadDiscovery) { IsBackground = true, Name = "wifi discovery" };
        discoveryThread.Start();
    }

    // The racket phone's packets: the first that comes is the racket; its name from its Hello.
    void ReadGame()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (!stopping)
        {
            byte[] bytes;
            try
            {
                bytes = game.Receive(ref from);
            }
            catch (Exception)
            {
                if (stopping)
                    return;
                continue; // (an ICMP "port unreachable" from a phone gone shows as an error here)
            }
            IPEndPoint current = client;
            if (current == null || !current.Equals(from))
            {
                // Another phone: it takes over only once the one playing has gone quiet.
                if (current != null && NowMs - Interlocked.Read(ref clientHeard) < 1000)
                    continue;
                client = new IPEndPoint(from.Address, from.Port);
                phone = from.Address.ToString();
            }
            Interlocked.Exchange(ref clientHeard, NowMs);
            now = BluetoothServer.State.Connected;
            if (bytes.Length >= 3 && bytes[1] == (byte)PhoneProtocol.Type.Hello)
            {
                int n = Math.Min(bytes[2], bytes.Length - 3);
                phone = Encoding.UTF8.GetString(bytes, 3, n);
                continue;
            }
            Received.Enqueue(bytes);
        }
    }

    // A phone asking where the host is: told straight back.
    void ReadDiscovery()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (!stopping)
        {
            try
            {
                byte[] bytes = discovery.Receive(ref from);
                if (Encoding.UTF8.GetString(bytes) == PhoneProtocol.WhereIsHost)
                {
                    byte[] answer = Encoding.UTF8.GetBytes(PhoneProtocol.HostHere + myName);
                    discovery.Send(answer, answer.Length, from);
                }
            }
            catch (Exception)
            {
                if (stopping)
                    return;
            }
        }
    }

    // Each second: "the match is here" to every phone on the local networks.
    public void Tick(double delta)
    {
        if (discovery == null || stopping)
            return;
        if ((broadcastsAge += (float)delta) > 5f)
        {
            broadcastsAge = 0f;
            broadcasts = PhoneProtocol.Broadcasts(); // (the hotspot may have come on meanwhile)
        }
        if ((announce += (float)delta) < 1f)
            return;
        announce = 0f;
        byte[] here = Encoding.UTF8.GetBytes(PhoneProtocol.HostHere + myName);
        foreach (IPAddress to in broadcasts)
        {
            try
            {
                discovery.Send(here, here.Length, new IPEndPoint(to, PhoneProtocol.DiscoveryPort));
            }
            catch (Exception)
            {
                // a network without a way out (no Wi-Fi yet): the next second
            }
        }
    }

    public void Send(byte[] bytes)
    {
        IPEndPoint to = client;
        if (to == null || game == null)
            return;
        lock (sendLock)
        {
            try
            {
                game.Send(bytes, bytes.Length, to);
            }
            catch (Exception)
            {
                // gone: it goes quiet, and PhoneHost lets it go
            }
        }
    }

    // Lets the racket phone go (gone quiet): waiting again; it is back with its next packet.
    public void Drop()
    {
        client = null;
        phone = "";
        now = BluetoothServer.State.Waiting;
    }

    public void Dispose()
    {
        stopping = true;
        now = BluetoothServer.State.Stopped;
        game?.Close();
        discovery?.Close();
        gameThread?.Join(500);
        discoveryThread?.Join(500);
        game = discovery = null;
    }
}
