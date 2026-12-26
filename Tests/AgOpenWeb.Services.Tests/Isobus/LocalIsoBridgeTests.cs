// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using AgOpenWeb.Services.Isobus;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary>The terminal's bus shared with the task controller (lud86 fork).</summary>
[TestFixture]
public class LocalIsoBridgeTests
{
    private static byte[] Packet(byte type, params byte[] body) => new byte[] { (byte)'A', (byte)'C', 1, type, 0, 0, (byte)(type == 1 ? body.Length / 16 : 0), 0 }.Concat(body).ToArray();

    private static UdpClient Client(int port)
    {
        var c = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        c.Client.ReceiveTimeout = 300;
        c.Connect(IPAddress.Loopback, port);
        return c;
    }

    private static byte[]? Next(UdpClient c)
    {
        IPEndPoint? from = null;
        try { return c.Receive(ref from); } catch (SocketException) { return null; }
    }

    [Test]
    public void Both_share_the_bus_and_nobody_hears_itself()
    {
        using var bridge = new LocalIsoBridge();
        Assert.That(bridge.Open(0), Is.True);
        var bus = new ConcurrentQueue<(uint, string, bool)>();
        using var a = Client(bridge.BoundPort); using var b = Client(bridge.BoundPort);

        bridge.SetBus((id, d, x) => bus.Enqueue((id, Convert.ToHexString(d), x)));
        a.Send(Packet(2, new byte[20]));
        Assert.That(Next(a), Is.Null, "no answer while the bus is down");
        bridge.SetUp(true);
        foreach (var c in new[] { a, b })
        {
            c.Send(Packet(2, new byte[20]));
            var ack = Next(c)!;
            Assert.That((ack.Length, ack[3], ack[8]), Is.EqualTo((36, (byte)3, (byte)0)));
        }

        bridge.ToClients(0x18EEFF26, new byte[] { 1, 2, 3 }, true);
        Assert.That(Convert.ToHexString(Next(a)![8..]), Is.EqualTo("26FFEE98030000000102030000000000"));
        Assert.That(Next(b), Is.Not.Null);

        a.Send(Packet(1, Convert.FromHexString("80FFCB8C080000001122334455667788")));
        var heard = Next(b);
        Assert.That(Convert.ToHexString(heard![8..]), Is.EqualTo("80FFCB8C080000001122334455667788"));
        Assert.That(bus.ToArray(), Is.EqualTo(new[] { (0x0CCBFF80u, "1122334455667788", true) }));
        Assert.That(Next(a), Is.Null, "its own frame doesn't come back");

        bridge.SetUp(false); // the link lost: known clients stay, nothing goes to the bus
        a.Send(Packet(1, Convert.FromHexString("80FFCB8C080000001122334455667788")));
        Thread.Sleep(100);
        Assert.That(bus, Has.Count.EqualTo(1));
        a.Send(Packet(2, new byte[20]));
        Assert.That(Next(a), Is.Not.Null);
        Assert.That(Next(b), Is.Not.Null, "the two still hear each other");
        b.Send(Packet(5)); Thread.Sleep(100);
        bridge.ToClients(1, default, true);
        Assert.That(Next(b), Is.Null);
    }

    [Test]
    public void A_stranger_and_a_damaged_packet_are_ignored()
    {
        using var bridge = new LocalIsoBridge();
        bridge.Open(0);
        int sent = 0;
        bridge.SetBus((_, _, _) => sent++); bridge.SetUp(true);
        using var a = Client(bridge.BoundPort);
        a.Send(Packet(1, new byte[16]));
        a.Send(Packet(2, new byte[20])); Next(a);
        a.Send(Packet(1, new byte[16])[..20]); a.Send(new byte[] { 1 });
        Thread.Sleep(200);
        Assert.That(sent, Is.Zero);
    }
}
