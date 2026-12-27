// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using AgOpenWeb.Services.Isobus;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary>Starting AOG-TaskController beside the app (lud86 fork).</summary>
[TestFixture]
public class TaskControllerLauncherTests
{
    [TestCase(0, "ok")]
    [TestCase(0xFF, "full")]
    public void The_box_is_asked_and_told_goodbye(int slot, string expected)
    {
        using var box = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        box.Client.ReceiveTimeout = 5000;
        byte[] hello = System.Array.Empty<byte>(), bye = hello;
        var answers = Task.Run(() =>
        {
            IPEndPoint? from = null;
            hello = box.Receive(ref from);
            box.Send(new byte[] { (byte)'A', (byte)'C', 1, 1, 0, 0, 0, 0, 0 }, from); // a bus frame first
            var ack = new byte[36]; ack[0] = (byte)'A'; ack[1] = (byte)'C'; ack[2] = 1; ack[3] = 3; ack[8] = (byte)slot;
            box.Send(ack, from);
            bye = box.Receive(ref from);
        });
        Assert.That(TaskControllerLauncher.AskBridge("127.0.0.1", ((IPEndPoint)box.Client.LocalEndPoint!).Port), Is.EqualTo(expected));
        answers.Wait();
        Assert.That((hello.Length, hello[3], bye[3]), Is.EqualTo((28, (byte)2, (byte)5)));
    }

    [TestCase("192.168.5.20", "", null)] // the network it starts with
    [TestCase("10.0.2.15", "", "[10,0,2]")]
    [TestCase("10.0.2.15", "{\"subnet\":[10,0,2],\"tcNumber\":2}", "[10,0,2]")]
    [TestCase("192.168.1.8", "{\"subnet\":[10,0,2],\"tcNumber\":2}", "[192,168,1]")]
    public void The_one_inside_the_app_is_told_the_network(string address, string had, string? subnet)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(dir, "settings.json");
            if (had.Length > 0) File.WriteAllText(file, had);
            TaskControllerLauncher.SetSubnet(dir, new[] { IPAddress.Parse(address) });
            if (subnet == null) { Assert.That(File.Exists(file), Is.False); return; }
            var now = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            Assert.That(now["subnet"]!.ToJsonString(), Is.EqualTo(subnet));
            if (had.Length > 0) Assert.That((int)now["tcNumber"]!, Is.EqualTo(2), "its other settings are kept");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void With_a_terminal_link_the_task_controller_waits_for_it()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var program = Path.Combine(dir, "tc"); File.WriteAllText(program, "");
            File.WriteAllText(Path.Combine(dir, TaskControllerLauncher.FileName), System.Text.Json.JsonSerializer.Serialize(new TaskControllerLauncher.Settings(Program: program)));
            using var bridge = new LocalIsoBridge(); bridge.Open(0);
            using var l = new TaskControllerLauncher(dir, () => false, bridge);
            bridge.SetBus((_, _, _) => { });
            l.Tick();
            Assert.That(l.State, Is.EqualTo("nolink"));
            Assert.That(l.StateJson(), Does.Contain("\"shared\":true"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void No_answer_is_said_and_only_an_address_is_taken_from_a_screen()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var l = new TaskControllerLauncher(dir, () => false, new LocalIsoBridge());
            l.Command("tcrun.address", "192.168.1.7 --x=y"); l.Command("tcrun.address", "1");
            Assert.That(l.StateJson(), Does.Contain("192.168.5.126"));
            l.Command("tcrun.address", "192.168.1.7"); l.Command("tcrun.auto", "0");
            l.Tick();
            Assert.That(l.State, Is.EqualTo("off"));
            using var again = new TaskControllerLauncher(dir, () => true);
            Assert.That(again.StateJson(), Does.Contain("192.168.1.7").And.Contain("\"auto\":false"));
            again.Tick();
            Assert.That(again.State, Is.EqualTo("running"));
            Assert.That(TaskControllerLauncher.AskBridge("not an address"), Is.EqualTo("nobridge"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
