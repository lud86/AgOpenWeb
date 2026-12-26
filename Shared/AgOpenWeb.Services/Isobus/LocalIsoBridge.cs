// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// One link to the implement bus for the terminal and for AOG-TaskController (lud86 fork). The terminal's link (an AOW
/// link box or a USB adapter) takes one program only; the task controller is given the same bus here, on this computer's
/// own address, in the ISOBridge protocol that it speaks already (UDP 9200). Every frame of the bus goes to both; what
/// one of them sends goes to the bus and to the other, as on a real one, and never back to its sender.
/// <para>A client is let in only while the terminal's link is up, so a task controller never starts on a bus that isn't
/// there. Listens on 127.0.0.1 only: nothing on the network can reach the bus through it.</para>
/// Threads: a reader of its own; frames come from the link's and the terminals' threads. One lock, held for a send.
/// </summary>
public sealed class LocalIsoBridge : IDisposable
{
    public const int Port = 9200;
    private const int Header = 8, FrameSize = 16, MaxClients = 4, GoneMs = 5000;
    private const byte Data = 1, Hello = 2, HelloAck = 3, Bye = 5;
    private const uint Extended = 0x80000000;

    /// <summary>A frame for the bus and the terminals.</summary>
    public delegate void FrameHandler(uint id, ReadOnlySpan<byte> data, bool extended);

    /// <summary>The app's own: the terminal's service gives it the bus, the task controller's launcher opens it.</summary>
    public static LocalIsoBridge Shared { get; } = new();

    private readonly object _lock = new();
    private readonly Dictionary<IPEndPoint, long> _clients = new();
    private readonly byte[] _out = new byte[Header + FrameSize];
    private ushort _sequence;
    private Socket? _socket;
    private volatile FrameHandler? _toBus;
    private volatile bool _up;

    /// <summary>A link is set up for the terminal, whether it is up or not.</summary>
    public bool Configured => _toBus != null;
    public bool Up => _up && _toBus != null;
    public bool Listening => _socket != null;

    /// <summary>The terminal's new link: where the clients' frames go. Null: there is none.</summary>
    public void SetBus(FrameHandler? toBus) { _up = false; _toBus = toBus; }
    public void SetUp(bool up) => _up = up;

    /// <summary>Starts listening; false when the port is taken.</summary>
    public bool Open(int port = Port)
    {
        lock (_lock)
        {
            if (_socket != null) return true;
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true, ReceiveBufferSize = 1 << 20 };
            try { s.Bind(new IPEndPoint(IPAddress.Loopback, port)); }
            catch (SocketException) { s.Dispose(); return false; }
            _socket = s;
            new Thread(() => Read(s)) { IsBackground = true, Name = "LocalIsoBridge" }.Start();
            return true;
        }
    }

    /// <summary>The port in use (tests ask for any).</summary>
    public int BoundPort => ((IPEndPoint)_socket!.LocalEndPoint!).Port;

    public void Dispose()
    {
        lock (_lock) { _socket?.Dispose(); _socket = null; _clients.Clear(); }
    }

    /// <summary>A frame from the bus, or one the terminals sent: to the clients.</summary>
    public void ToClients(uint id, ReadOnlySpan<byte> data, bool extended) => ToClients(id, data, extended, null);

    private void ToClients(uint id, ReadOnlySpan<byte> data, bool extended, IPEndPoint? sender)
    {
        lock (_lock)
        {
            if (_socket == null || _clients.Count == 0 || data.Length > 8) return;
            Head(_out, Data, 1);
            var f = _out.AsSpan(Header);
            f.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(f, (id & 0x1FFFFFFF) | (extended ? Extended : 0));
            f[4] = (byte)data.Length;
            data.CopyTo(f[8..]);
            foreach (var c in _clients.Keys) if (!c.Equals(sender)) Send(_out, c);
        }
    }

    private void Head(Span<byte> b, byte type, byte count)
    {
        b[0] = (byte)'A'; b[1] = (byte)'C'; b[2] = 1; b[3] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(b[4..], _sequence++);
        b[6] = count; b[7] = 0;
    }

    private void Send(byte[] b, IPEndPoint to)
    {
        try { _socket?.SendTo(b, to); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { } // it is gone: dropped after GoneMs
    }

    private void Read(Socket s)
    {
        var b = new byte[2048];
        while (true)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try { n = s.ReceiveFrom(b, ref from); }
            catch (ObjectDisposedException) { return; }
            // Windows says a client's closed port here: nothing wrong with this socket.
            catch (SocketException) { if (_socket != s) return; Thread.Sleep(1); continue; }
            if (n >= Header && b[0] == 'A' && b[1] == 'C' && b[2] == 1) Take(b.AsSpan(0, n), (IPEndPoint)from);
        }
    }

    private void Take(ReadOnlySpan<byte> b, IPEndPoint from)
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
            if (b[3] == Bye) { _clients.Remove(from); return; }
            if (b[3] == Hello)
            {
                foreach (var c in _clients.Where(c => now - c.Value > GoneMs).Select(c => c.Key).ToList()) _clients.Remove(c);
                bool known = _clients.ContainsKey(from);
                if (!known && !Up) return; // no bus: no answer
                var ack = new byte[Header + 28];
                Head(ack, HelloAck, 0);
                if (!known && _clients.Count >= MaxClients) ack[Header] = 0xFF; // full
                else _clients[from] = now;
                Send(ack, from);
                return;
            }
            if (b[3] != Data || !_clients.ContainsKey(from)) return;
        }
        int count = b[6];
        if (b.Length != Header + count * FrameSize) return;
        for (int i = 0; i < count; i++)
        {
            var f = b.Slice(Header + i * FrameSize, FrameSize);
            if (f[4] > 8) continue;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(f);
            var data = f.Slice(8, f[4]);
            bool extended = (id & Extended) != 0;
            id &= 0x1FFFFFFF;
            if (_up) _toBus?.Invoke(id, data, extended);
            ToClients(id, data, extended, from);
        }
    }
}
