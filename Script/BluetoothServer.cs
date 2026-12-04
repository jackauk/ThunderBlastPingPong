using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

// A Bluetooth RFCOMM server on Windows for the phone controller (PhoneHost): it opens a Bluetooth
// socket on a free channel, registers the game's service (PhoneProtocol.Service) in the PC's
// service list so the phone can find it by that ID (Android's createRfcommSocketToServiceRecord),
// and waits for the phone; one phone at a time, waiting again when it goes. Bytes from the phone
// are queued for the game's thread; Send writes to the phone.
//
// Written on Windows sockets directly (AF_BTH, and WSASetService for the service record): the
// usual .NET Bluetooth library does not support Windows on the .NET this project builds with.
// The phone must be paired with the PC first (Windows' Bluetooth settings).
public sealed class BluetoothServer : IPhoneLink
{
    const int AF_BTH = 32, BTHPROTO_RFCOMM = 3, NS_BTH = 16, RNRSERVICE_REGISTER = 0, RNRSERVICE_DELETE = 2, SOCK_STREAM = 1;
    const uint BT_PORT_ANY = 0xFFFFFFFF;

    public enum State { Starting, NoBluetooth, Waiting, Connected, Stopped }

    volatile State now = State.Starting;
    volatile string problem = "", phone = ""; // phone: the connected phone's Bluetooth address
    public State Now { get => now; private set => now = value; }
    public string Problem { get => problem; private set => problem = value; }
    public string Phone { get => phone; private set => phone = value; }
    public uint Channel { get; private set; }
    public string Where => $"channel {Channel}";
    public ConcurrentQueue<byte[]> Received { get; } = new();

    Socket listener, client;
    readonly object sendLock = new();
    Thread thread;
    volatile bool stopping;
    IntPtr serviceGuid, sockaddr, csAddr;
    bool registered;

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Bluetooth server" };
        thread.Start();
    }

    void Run()
    {
        try
        {
            listener = new Socket((AddressFamily)AF_BTH, SocketType.Stream, (ProtocolType)BTHPROTO_RFCOMM);
            listener.Bind(new BthEndPoint { Port = BT_PORT_ANY });
            listener.Listen(1);
            Channel = ((BthEndPoint)listener.LocalEndPoint).Port;
            Register();
        }
        catch (Exception e)
        {
            Problem = e is SocketException se && se.SocketErrorCode is SocketError.NetworkDown or SocketError.AddressFamilyNotSupported
                ? "Bluetooth is off or missing on this PC"
                : $"Bluetooth could not start: {e.Message}";
            Now = State.NoBluetooth;
            return;
        }

        var buffer = new byte[256];
        while (!stopping)
        {
            Now = State.Waiting;
            try
            {
                client = listener.Accept();
                Phone = client.RemoteEndPoint is BthEndPoint ep ? ep.Address.ToString("X12") : "phone";
                Now = State.Connected;
                while (!stopping)
                {
                    int n = client.Receive(buffer);
                    if (n <= 0)
                        break;
                    var bytes = new byte[n];
                    Array.Copy(buffer, bytes, n);
                    Received.Enqueue(bytes);
                }
            }
            catch (Exception e) when (!stopping)
            {
                Problem = $"phone connection lost: {e.Message}";
            }
            catch
            {
                // stopping
            }
            lock (sendLock)
            {
                client?.Dispose();
                client = null;
            }
            Phone = "";
        }
    }

    public void Send(byte[] bytes)
    {
        lock (sendLock)
        {
            try
            {
                client?.Send(bytes);
            }
            catch (Exception e)
            {
                Problem = $"could not send to the phone: {e.Message}";
            }
        }
    }

    // Lets the phone go: its socket closed, the server waits again.
    public void Drop()
    {
        lock (sendLock)
            client?.Dispose();
    }

    // The service record: the game's service ID on the RFCOMM channel the socket got.
    void Register()
    {
        serviceGuid = Marshal.AllocHGlobal(16);
        Marshal.Copy(PhoneProtocol.Service.ToByteArray(), 0, serviceGuid, 16);
        byte[] address = new BthEndPoint { Port = Channel }.Bytes();
        sockaddr = Marshal.AllocHGlobal(address.Length);
        Marshal.Copy(address, 0, sockaddr, address.Length);
        var info = new CSADDR_INFO
        {
            LocalAddr = new SOCKET_ADDRESS { lpSockaddr = sockaddr, iSockaddrLength = address.Length },
            RemoteAddr = new SOCKET_ADDRESS { lpSockaddr = sockaddr, iSockaddrLength = address.Length },
            iSocketType = SOCK_STREAM,
            iProtocol = BTHPROTO_RFCOMM,
        };
        csAddr = Marshal.AllocHGlobal(Marshal.SizeOf<CSADDR_INFO>());
        Marshal.StructureToPtr(info, csAddr, false);
        var query = Query();
        if (WSASetService(ref query, RNRSERVICE_REGISTER, 0) != 0)
            throw new SocketException(Marshal.GetLastWin32Error());
        registered = true;
    }

    WSAQUERYSET Query() => new()
    {
        dwSize = Marshal.SizeOf<WSAQUERYSET>(),
        lpszServiceInstanceName = PhoneProtocol.ServiceName,
        lpServiceClassId = serviceGuid,
        lpszComment = "Phone racket for " + PhoneProtocol.ServiceName,
        dwNameSpace = NS_BTH,
        dwNumberOfCsAddrs = 1,
        lpcsaBuffer = csAddr,
    };

    public void Dispose()
    {
        stopping = true;
        Now = State.Stopped;
        try
        {
            if (registered)
            {
                var query = Query();
                WSASetService(ref query, RNRSERVICE_DELETE, 0);
            }
        }
        catch
        {
            // already gone
        }
        lock (sendLock)
            client?.Dispose();
        listener?.Dispose();
        foreach (IntPtr p in new[] { serviceGuid, sockaddr, csAddr })
            if (p != IntPtr.Zero)
                Marshal.FreeHGlobal(p);
        serviceGuid = sockaddr = csAddr = IntPtr.Zero;
    }

    // SOCKADDR_BTH: the family, the device's address, a service ID and the RFCOMM channel,
    // packed into 30 bytes.
    sealed class BthEndPoint : EndPoint
    {
        public ulong Address;
        public Guid ServiceId;
        public uint Port;

        public override AddressFamily AddressFamily => (AddressFamily)AF_BTH;

        public byte[] Bytes()
        {
            var b = new byte[30];
            BitConverter.GetBytes((ushort)AF_BTH).CopyTo(b, 0);
            BitConverter.GetBytes(Address).CopyTo(b, 2);
            ServiceId.ToByteArray().CopyTo(b, 10);
            BitConverter.GetBytes(Port).CopyTo(b, 26);
            return b;
        }

        public override SocketAddress Serialize()
        {
            byte[] b = Bytes();
            var sa = new SocketAddress((AddressFamily)AF_BTH, b.Length);
            for (int i = 2; i < b.Length; i++)
                sa[i] = b[i];
            return sa;
        }

        public override EndPoint Create(SocketAddress sa)
        {
            var b = new byte[30];
            for (int i = 0; i < b.Length && i < sa.Size; i++)
                b[i] = sa[i];
            return new BthEndPoint
            {
                Address = BitConverter.ToUInt64(b, 2),
                ServiceId = new Guid(new ReadOnlySpan<byte>(b, 10, 16)),
                Port = BitConverter.ToUInt32(b, 26),
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SOCKET_ADDRESS
    {
        public IntPtr lpSockaddr;
        public int iSockaddrLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CSADDR_INFO
    {
        public SOCKET_ADDRESS LocalAddr;
        public SOCKET_ADDRESS RemoteAddr;
        public int iSocketType;
        public int iProtocol;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WSAQUERYSET
    {
        public int dwSize;
        public string lpszServiceInstanceName;
        public IntPtr lpServiceClassId;
        public IntPtr lpVersion;
        public string lpszComment;
        public int dwNameSpace;
        public IntPtr lpNSProviderId;
        public string lpszContext;
        public int dwNumberOfProtocols;
        public IntPtr lpafpProtocols;
        public string lpszQueryString;
        public int dwNumberOfCsAddrs;
        public IntPtr lpcsaBuffer;
        public int dwOutputFlags;
        public IntPtr lpBlob;
    }

    [DllImport("ws2_32.dll", EntryPoint = "WSASetServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int WSASetService(ref WSAQUERYSET query, int operation, int controlFlags);
}
