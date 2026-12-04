using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// The racket phone's Wi-Fi link to the match (PhoneController uses it beside Bluetooth): finds
// the host on the local network by itself (it hears the host's announcements, and asks each
// second until it has an answer), then sends it the motion as UDP packets and takes the host's
// messages (Status, Vibrate, Ping) from it. Usable while the host is heard; Live while the host's
// own messages come (it answers the phone's packets: the link works both ways).
public sealed class RacketWifi : IDisposable
{
    UdpClient discovery, game;
    Thread discoveryThread, gameThread;
    volatile bool stopping;
    volatile IPEndPoint host;
    volatile string hostName = "";
    long hostHeard = -100_000, hostSent = -100_000; // ms: last heard of / last message from the host
    readonly ConcurrentQueue<(PhoneProtocol.Type Type, byte[] Payload)> into;
    float ask, hello;
    System.Collections.Generic.List<IPAddress> broadcasts = new();
    float broadcastsAge = 99f;
    string myName = "";

    static long NowMs => System.Environment.TickCount64;

    public RacketWifi(ConcurrentQueue<(PhoneProtocol.Type, byte[])> into) => this.into = into;

    public string HostName => hostName;
    public bool Usable => host != null && NowMs - Interlocked.Read(ref hostHeard) < 3000;
    public bool Live => host != null && NowMs - Interlocked.Read(ref hostSent) < 2000;
    public string Problem { get; private set; } = "";

    public void Start()
    {
        myName = PhoneProtocol.DeviceName();
        try
        {
            discovery = new UdpClient { EnableBroadcast = true };
            discovery.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            discovery.Client.Bind(new IPEndPoint(IPAddress.Any, PhoneProtocol.DiscoveryPort));
            game = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        }
        catch (Exception e)
        {
            Problem = $"Wi-Fi could not start ({e.Message})";
            return;
        }
        discoveryThread = new Thread(ReadDiscovery) { IsBackground = true, Name = "wifi discovery" };
        discoveryThread.Start();
        gameThread = new Thread(ReadGame) { IsBackground = true, Name = "wifi host" };
        gameThread.Start();
    }

    // The host saying where it is (its announcement, or its answer to the phone asking).
    void ReadDiscovery()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (!stopping)
        {
            try
            {
                string text = Encoding.UTF8.GetString(discovery.Receive(ref from));
                if (!text.StartsWith(PhoneProtocol.HostHere))
                    continue; // (its own question, broadcast)
                IPEndPoint known = host;
                // A host already in use stays the host while it is heard.
                if (known != null && !known.Address.Equals(from.Address) && NowMs - Interlocked.Read(ref hostHeard) < 3000)
                    continue;
                if (known == null || !known.Address.Equals(from.Address))
                    host = new IPEndPoint(from.Address, PhoneProtocol.GamePort);
                hostName = text[PhoneProtocol.HostHere.Length..];
                Interlocked.Exchange(ref hostHeard, NowMs);
            }
            catch (Exception)
            {
                if (stopping)
                    return;
            }
        }
    }

    // The host's messages.
    void ReadGame()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        var reader = new PhoneProtocol.Reader();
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
                continue; // ("port unreachable" while the host is not running yet)
            }
            Interlocked.Exchange(ref hostSent, NowMs);
            Interlocked.Exchange(ref hostHeard, NowMs);
            reader.Add(bytes, bytes.Length);
            while (reader.Next(out PhoneProtocol.Type type, out byte[] payload))
                into.Enqueue((type, payload));
        }
    }

    // Each frame, on the game's thread: asks where the host is (each second until it answers),
    // and tells it this phone's name (each second).
    public void Tick(double delta)
    {
        if (discovery == null || stopping)
            return;
        if ((broadcastsAge += (float)delta) > 5f)
        {
            broadcastsAge = 0f;
            broadcasts = PhoneProtocol.Broadcasts();
        }
        if (!Live && (ask += (float)delta) > 1f)
        {
            ask = 0f;
            byte[] question = Encoding.UTF8.GetBytes(PhoneProtocol.WhereIsHost);
            foreach (IPAddress to in broadcasts)
            {
                try
                {
                    discovery.Send(question, question.Length, new IPEndPoint(to, PhoneProtocol.DiscoveryPort));
                }
                catch (Exception)
                {
                    // no Wi-Fi yet: the next second
                }
            }
        }
        if (Usable && (hello += (float)delta) > 1f)
        {
            hello = 0f;
            Send(PhoneProtocol.HelloFrame(myName));
        }
    }

    public void Send(byte[] bytes)
    {
        IPEndPoint to = host;
        if (to == null || game == null)
            return;
        try
        {
            game.Send(bytes, bytes.Length, to);
        }
        catch (Exception)
        {
            // the network went: it stops being Usable when the host is no longer heard
        }
    }

    public void Dispose()
    {
        stopping = true;
        discovery?.Close();
        game?.Close();
        discoveryThread?.Join(500);
        gameThread?.Join(500);
        discovery = game = null;
    }
}
