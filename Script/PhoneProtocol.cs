using Godot;
using System;
using System.Collections.Generic;

// What the phone (the player's racket, PhoneController) and the PC (the host, PhoneHost) send
// each other over Bluetooth. Each message: a start byte, its type, its length, then the bytes:
//  - Motion (phone to PC, about 60 a second): the phone's gravity (m/s², the phone's axes: x to
//    the right of the screen, y to its top, z out of the screen) and its gyroscope (rad/s about
//    those axes), the controller's settings, and its accelerometer (m/s², gravity included,
//    the same axes: the phone's moves through space), when it was read (seconds on the phone's
//    clock) and the phone's turn about the vertical summed on the phone tick by tick (radians):
//    the host works from the phone's own times and sums, so messages bunched or spread by the
//    radio do not change the turn;
//  - Vibrate (PC to phone): buzz for so many milliseconds, so strong, when the player's racket
//    meets the ball;
//  - Status (PC to phone): a line to show on the phone (connected, the score);
//  - Hello (phone to host, over Wi-Fi, each second): the phone's name;
//  - Ping (host to phone, twice a second) and Pong (the phone sends it straight back): the time
//    there and back, for the host's readout.
// Over Bluetooth the phone and the host find each other by the game's service ID. Over Wi-Fi
// (the same Wi-Fi, or one phone's hotspot) each message is a UDP packet to the host's GamePort;
// the host announces itself on DiscoveryPort to the local network ("TBPP!" and its name), and
// answers a phone asking ("TBPP?").
public static class PhoneProtocol
{
    public const int GamePort = 47810, DiscoveryPort = 47811;
    public const string HostHere = "TBPP!", WhereIsHost = "TBPP?";

    // The host phone's hotspot, set once in its settings (an app may not set it): named
    // pingpong-<anything>, with the game's password. The racket phone joins it once in its Wi-Fi
    // settings; Android then joins it by itself whenever it is on.
    public const string HotspotName = "pingpong-", HotspotPassword = "pingpong2026";

    // Where to reach every phone on the local networks this device is on: each private IPv4
    // network's broadcast (taken as a /24, as phones' hotspots and home Wi-Fi are), and the
    // general broadcast. (Godot's addresses: .NET's network interfaces are not there on Android.)
    public static System.Collections.Generic.List<System.Net.IPAddress> Broadcasts()
    {
        var all = new System.Collections.Generic.List<System.Net.IPAddress> { System.Net.IPAddress.Broadcast };
        foreach (string address in IP.GetLocalAddresses())
        {
            if (!System.Net.IPAddress.TryParse(address, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                continue;
            byte[] b = ip.GetAddressBytes();
            bool local = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168);
            if (local)
                all.Add(new System.Net.IPAddress(new byte[] { b[0], b[1], b[2], 255 }));
        }
        return all;
    }

    // This device's name, for the other phone's screen.
    public static string DeviceName() =>
        OS.GetName() == "Android" ? OS.GetModelName() : System.Environment.MachineName;

    public static readonly Guid Service = new("6e3f2a40-8f5b-4c1e-9d2a-5b7c3e1f0a11");
    public const string ServiceName = "Thunder Blast Ping Pong";

    const byte Start = 0xA5;
    public enum Type : byte { Motion = 1, Vibrate = 2, Status = 3, Hello = 4, Ping = 5, Pong = 6 }

    public static byte[] HelloFrame(string name)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(name);
        if (utf8.Length > 60)
            Array.Resize(ref utf8, 60);
        return Frame(Type.Hello, utf8);
    }

    // The host's time in milliseconds; the phone sends it back as it is.
    public static byte[] PingFrame(uint ms) => Frame(Type.Ping, BitConverter.GetBytes(ms));

    // Controller settings carried in each Motion.
    [Flags]
    public enum Flags : byte { None = 0, Calibrate = 1, SwapAcross = 2, SwapUpDown = 4, SwapFlick = 8, AutoDepth = 16 }

    // AcrossGain / DepthGain: the player's speed settings, left / right and in / out (how far the racket moves for the
    // phone's move, 1 = as far), set on the phone.
    // Mag: the phone's compass (the magnetic field, µT, the phone's axes), for which way the
    // table is (RemoteRacket); zero from phones without it.
    public record struct Motion(Vector3 Gravity, Vector3 Gyro, Flags Flags, Vector3 Accel = default, float At = 0f, float Turn = 0f,
        float AcrossGain = 1f, float DepthGain = 1f, Vector3 Mag = default);

    // 6 floats, the flags, 5 floats (Accel, At, Turn), the two gains as bytes (x 1/50), then 3
    // floats (Mag); older phones send 25 (no Accel), 37 (no At, Turn), 45 (no gains) or 47 (no Mag)
    public const int MotionSize = 59;

    public static byte[] Frame(Type type, byte[] payload)
    {
        var bytes = new byte[3 + payload.Length];
        bytes[0] = Start;
        bytes[1] = (byte)type;
        bytes[2] = (byte)payload.Length;
        payload.CopyTo(bytes, 3);
        return bytes;
    }

    public static byte[] MotionFrame(Motion m)
    {
        var p = new byte[MotionSize];
        int at = 0;
        foreach (float f in new[] { m.Gravity.X, m.Gravity.Y, m.Gravity.Z, m.Gyro.X, m.Gyro.Y, m.Gyro.Z })
        {
            BitConverter.GetBytes(f).CopyTo(p, at);
            at += 4;
        }
        p[24] = (byte)m.Flags;
        at = 25;
        foreach (float f in new[] { m.Accel.X, m.Accel.Y, m.Accel.Z, m.At, m.Turn })
        {
            BitConverter.GetBytes(f).CopyTo(p, at);
            at += 4;
        }
        p[45] = (byte)Math.Clamp((int)MathF.Round(m.AcrossGain * 50f), 1, 255);
        p[46] = (byte)Math.Clamp((int)MathF.Round(m.DepthGain * 50f), 1, 255);
        at = 47;
        foreach (float f in new[] { m.Mag.X, m.Mag.Y, m.Mag.Z })
        {
            BitConverter.GetBytes(f).CopyTo(p, at);
            at += 4;
        }
        return Frame(Type.Motion, p);
    }

    public static byte[] VibrateFrame(int ms, float strength)
    {
        ms = Math.Clamp(ms, 1, 1000);
        return Frame(Type.Vibrate, new[] { (byte)(ms & 0xFF), (byte)(ms >> 8), (byte)Math.Clamp((int)(strength * 255f), 1, 255) });
    }

    public static byte[] StatusFrame(string text)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(text);
        if (utf8.Length > 200)
            Array.Resize(ref utf8, 200);
        return Frame(Type.Status, utf8);
    }

    public static Motion ReadMotion(byte[] p) => new(
        new Vector3(BitConverter.ToSingle(p, 0), BitConverter.ToSingle(p, 4), BitConverter.ToSingle(p, 8)),
        new Vector3(BitConverter.ToSingle(p, 12), BitConverter.ToSingle(p, 16), BitConverter.ToSingle(p, 20)),
        (Flags)p[24],
        p.Length >= 37 ? new Vector3(BitConverter.ToSingle(p, 25), BitConverter.ToSingle(p, 29), BitConverter.ToSingle(p, 33)) : Vector3.Zero,
        p.Length >= 45 ? BitConverter.ToSingle(p, 37) : 0f,
        p.Length >= 45 ? BitConverter.ToSingle(p, 41) : 0f,
        p.Length >= 47 ? p[45] / 50f : 1f,
        p.Length >= 47 ? p[46] / 50f : 1f,
        p.Length >= 59 ? new Vector3(BitConverter.ToSingle(p, 47), BitConverter.ToSingle(p, 51), BitConverter.ToSingle(p, 55)) : Vector3.Zero);

    // Collects bytes as they come and hands out whole messages; anything out of step is skipped
    // up to the next start byte.
    public sealed class Reader
    {
        readonly List<byte> buffer = new();

        public void Add(byte b) => buffer.Add(b);

        public void Add(byte[] bytes, int count)
        {
            for (int i = 0; i < count; i++)
                buffer.Add(bytes[i]);
        }

        public bool Next(out Type type, out byte[] payload)
        {
            type = 0;
            payload = null;
            while (buffer.Count > 0 && buffer[0] != Start)
                buffer.RemoveAt(0);
            if (buffer.Count < 3 || buffer.Count < 3 + buffer[2])
                return false;
            type = (Type)buffer[1];
            int length = buffer[2];
            payload = buffer.GetRange(3, length).ToArray();
            buffer.RemoveRange(0, 3 + length);
            return true;
        }
    }
}
