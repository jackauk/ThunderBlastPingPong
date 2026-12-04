using System;
using System.Collections.Concurrent;

// The match's end of the Bluetooth link to the racket phone (PhoneHost uses it): on a PC the
// Windows server (BluetoothServer), on an Android phone hosting the match Android's own
// (AndroidBluetoothServer). One racket phone at a time; it waits again when the phone goes.
public interface IPhoneLink : IDisposable
{
    BluetoothServer.State Now { get; }
    string Problem { get; }
    string Phone { get; }       // the connected racket phone
    string Where { get; }       // how the racket phone finds this host, for the screen
    ConcurrentQueue<byte[]> Received { get; }

    void Start();
    void Send(byte[] bytes);
    void Drop();                // lets the connected phone go (a link gone quiet), waiting again
    void Tick(double delta) { } // each frame, on the game's thread
    string Kind => "Bluetooth"; // the way it reaches the phone, for the screen
}
