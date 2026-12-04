using System;
using System.Collections.Concurrent;

// The match's link to the racket phone over Wi-Fi and Bluetooth at once (PhoneHost uses it):
// the racket phone uses Wi-Fi when the two are on the same network (one phone's hotspot, or the
// same Wi-Fi), Bluetooth otherwise. The phone's messages are taken from the link they came by
// last (when both are up, Wi-Fi), so the racket moves on without a pause when the phone changes
// link. Bluetooth off or not allowed yet is tried again every few seconds; Wi-Fi goes on.
public sealed class PhoneLinks : IPhoneLink
{
    const float BluetoothRetry = 3f;

    readonly WifiPhoneServer wifi = new();
    readonly Func<IPhoneLink> newBluetooth;
    IPhoneLink bluetooth;
    float retry;
    IPhoneLink active;                 // the link the phone's messages come by
    long wifiAt = -1, bluetoothAt = -1; // when each last brought something (ms)

    public PhoneLinks(Func<IPhoneLink> newBluetooth) => this.newBluetooth = newBluetooth;

    public ConcurrentQueue<byte[]> Received { get; } = new();

    public BluetoothServer.State Now =>
        wifi.Now == BluetoothServer.State.Connected || bluetooth?.Now == BluetoothServer.State.Connected ? BluetoothServer.State.Connected
        : wifi.Now == BluetoothServer.State.Waiting || bluetooth?.Now == BluetoothServer.State.Waiting ? BluetoothServer.State.Waiting
        : wifi.Now == BluetoothServer.State.Starting ? BluetoothServer.State.Starting
        : BluetoothServer.State.NoBluetooth;

    IPhoneLink Shown => active ?? (wifi.Now == BluetoothServer.State.Connected ? wifi : bluetooth?.Now == BluetoothServer.State.Connected ? bluetooth : null);

    public string Phone => Shown?.Phone ?? "";
    public string Kind => Shown?.Kind ?? "";

    public string Problem => wifi.Problem != "" && bluetooth != null && bluetooth.Problem != "" ? $"{wifi.Problem}; {bluetooth.Problem}"
        : Now == BluetoothServer.State.NoBluetooth ? (wifi.Problem != "" ? wifi.Problem : bluetooth?.Problem ?? "")
        : "";

    public string Where
    {
        get
        {
            string byBluetooth = bluetooth == null ? "Bluetooth: none here"
                : bluetooth.Now == BluetoothServer.State.NoBluetooth ? $"Bluetooth: {bluetooth.Problem}"
                : $"Bluetooth: {bluetooth.Where}";
            string byWifi = wifi.Now == BluetoothServer.State.NoBluetooth ? $"Wi-Fi: {wifi.Problem}" : $"Wi-Fi: {wifi.Where}";
            return $"{byWifi}; or {byBluetooth}";
        }
    }

    public void Start()
    {
        wifi.Start();
        bluetooth = newBluetooth?.Invoke();
        bluetooth?.Start();
    }

    public void Tick(double delta)
    {
        wifi.Tick(delta);
        bluetooth?.Tick(delta);
        if (bluetooth?.Now == BluetoothServer.State.NoBluetooth && (retry += (float)delta) > BluetoothRetry)
        {
            retry = 0f;
            bluetooth.Dispose();
            bluetooth = newBluetooth();
            bluetooth.Start();
        }
        long now = System.Environment.TickCount64;
        bool fromWifi = !wifi.Received.IsEmpty, fromBluetooth = bluetooth != null && !bluetooth.Received.IsEmpty;
        if (fromWifi)
            wifiAt = now;
        if (fromBluetooth)
            bluetoothAt = now;
        // The link that brought something last; Wi-Fi when both are bringing.
        bool wifiUp = wifi.Now == BluetoothServer.State.Connected, bluetoothUp = bluetooth?.Now == BluetoothServer.State.Connected;
        active = wifiUp && (!bluetoothUp || wifiAt >= bluetoothAt - 200) ? wifi
            : bluetoothUp ? bluetooth
            : null;
        while (wifi.Received.TryDequeue(out byte[] bytes))
            if (active == wifi)
                Received.Enqueue(bytes);
        if (bluetooth != null)
            while (bluetooth.Received.TryDequeue(out byte[] bytes))
                if (active == bluetooth)
                    Received.Enqueue(bytes);
    }

    public void Send(byte[] bytes) => Shown?.Send(bytes);

    public void Drop()
    {
        (Shown ?? wifi).Drop();
        active = null;
    }

    public void Dispose()
    {
        wifi.Dispose();
        bluetooth?.Dispose();
    }
}
