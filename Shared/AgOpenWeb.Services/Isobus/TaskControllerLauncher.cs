// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// Starts AOG-TaskController beside the app and stops it with the app, as AgIO does for AgOpenGPS (lud86 fork). It is
/// given the terminal's own link to the bus (<see cref="LocalIsoBridge"/>) when there is one, else the box's ISOBridge, and
/// started only once that answers (the task controller gives up at once otherwise) and none runs yet; one started by hand or by AgIO is left alone. One that ends is started again, less and less often.
/// <para>A screen may turn it on or off and give the box's address. The program's own path is found on this computer or
/// written in <c>task-controller.json</c> by hand: it is never taken from a screen, or anyone on the network could have
/// this computer run a program of their choice.</para>
/// Threads: a timer of its own and the web commands, under one lock; the box is asked outside it.
/// </summary>
public sealed class TaskControllerLauncher : IDisposable
{
    public const string FileName = "task-controller.json", ProgramName = "AOG-TaskController", Bridge = "ISOBridge";
    private const int BridgePort = 9200;

    /// <summary>The program that came inside the app (Android); null elsewhere. Set once, before the backend starts.</summary>
    public static string? Bundled { get; set; }

    /// <summary>What is kept in the file. Channel is the box's address for the ISOBridge.</summary>
    public sealed record Settings(bool Auto = true, string Adapter = Bridge, string Channel = "192.168.5.126", int Instance = 1, string Program = "");

    private readonly object _lock = new();
    private readonly string _file;
    private readonly Func<bool> _heard;
    private Settings _settings;
    private Process? _ours;
    private Timer? _timer;
    private readonly LocalIsoBridge _shared;
    private string _channel = "";  // what ours was started with
    private int _busy, _failures;
    private long _next, _startedAt;
    private bool _stopped;
    private string _state = "off";

    /// <param name="heard">Whether a task controller's heartbeat is heard.</param>
    /// <param name="shared">The terminal's link shared on this computer.</param>
    public TaskControllerLauncher(string dataFolder, Func<bool> heard, LocalIsoBridge? shared = null)
    {
        _shared = shared ?? LocalIsoBridge.Shared;
        _file = Path.Combine(dataFolder, FileName);
        _heard = heard;
        _settings = Read();
    }

    // The terminal's link is set up: the task controller uses it too.
    private bool ViaTerminal(Settings s) => s.Adapter == Bridge && _shared.Configured;

    public void Start() => _timer ??= new Timer(_ =>
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try { Tick(); }
        catch (Exception ex) { Debug.WriteLine($"[TaskController] {ex}"); }
        finally { Volatile.Write(ref _busy, 0); }
    }, null, 2000, 1000);

    /// <summary>off, noprogram, nobridge, nolink (the terminal's link is down), full, starting, running, silent (it runs but isn't heard), failed.</summary>
    public string State { get { lock (_lock) return _state; } }

    private void Set(string state) { lock (_lock) _state = state; }

    public void Tick()
    {
        Settings s;
        bool running;
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_stopped) return;
            s = _settings;
            running = _ours is { HasExited: false };
            if (_ours != null && !running)
            {
                // It ran well for a while: a new count. Else wait 5, 10, 20 s, at most a minute.
                _failures = now - _startedAt > 60000 ? 0 : _failures + 1;
                _next = now + Math.Min(60000, 5000 << Math.Min(_failures, 4));
                _ours.Dispose(); _ours = null;
                _state = "failed";
            }
        }
        bool shared = ViaTerminal(s);
        if (shared) _shared.Open();
        var channel = shared ? "127.0.0.1" : s.Channel;
        if (running && _channel != channel)
        {
            // The terminal was given a link, or lost its setting: ours starts again on the right one.
            Process? old;
            lock (_lock) { old = _ours; _ours = null; _next = 0; _failures = 0; }
            if (old != null) End(old);
            return;
        }
        if (_heard()) { Set("running"); return; }
        if (running) { Set(now - _startedAt > 15000 ? "silent" : "starting"); return; }
        if (!s.Auto) { Set("off"); return; }
        if (now < _next) return;
        if (AnotherRuns()) { Set("silent"); return; }
        var program = FindProgram(s);
        if (program == null) { Set("noprogram"); return; }
        if (shared)
        {
            if (!_shared.Listening) { Set("port"); return; }
            if (!_shared.Up) { Set("nolink"); return; }
        }
        else if (s.Adapter == Bridge)
        {
            var answer = AskBridge(channel);
            if (answer != "ok") { Set(answer); return; }
        }
        TrimLogs(Path.Combine(IsobusToolService.TaskControllerFolder(), "logs"));
        lock (_lock)
        {
            if (_stopped || _settings != s) return;
            try
            {
                if (program == Bundled) SetSubnet(IsobusToolService.TaskControllerFolder(), LocalAddresses());
                _ours = Process.Start(StartInfo(program, s with { Channel = channel }));
                _startedAt = now;
                _channel = channel;
                _state = "starting";
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                _next = now + 60000; _state = "failed";
            }
        }
    }

    /// <summary>The options AgIO gives it, for this box; it writes its log too, or nothing is left to read after a fault.</summary>
    public static ProcessStartInfo StartInfo(string program, Settings s)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(program) ?? "" };
        foreach (var a in new[] { "--can_adapter=" + s.Adapter, "--can_channel=" + s.Channel, "--tc_number_mode=manual",
            FormattableString.Invariant($"--tc_function_instance={s.Instance}"), "--tecu_enabled=false",
            "--log2file", "--log_level=debug" }) info.ArgumentList.Add(a);
        return info;
    }

    // Only a log started by this app ends its first line so: AgIO gives the same two options the other way round.
    private const string OurLogMark = "--log2file --log_level=debug";
    public const int LogsKept = 20;
    public const long LogBytesKept = 300_000_000;

    /// <summary>The task controller never removes a log, and a day's work is some 60 MB: before a start the oldest of
    /// those this app had written go, past <paramref name="count"/> files or <paramref name="bytes"/>. Others are left alone.</summary>
    public static void TrimLogs(string folder, int count = LogsKept, long bytes = LogBytesKept)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            long total = 0;
            int kept = 0;
            foreach (var f in new DirectoryInfo(folder).GetFiles(ProgramName + "_*.log").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                try
                {
                    string? first;
                    using (var reader = new StreamReader(new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) first = reader.ReadLine();
                    if (first?.TrimEnd().EndsWith(OurLogMark, StringComparison.Ordinal) != true) continue;
                    total += f.Length;
                    // The newest is always kept: it is the one to read after a fault.
                    if (++kept > 1 && (kept > count || total > bytes)) f.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine($"[TaskController] {ex.Message}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine($"[TaskController] {ex.Message}"); }
    }

    private static bool AnotherRuns()
    {
        var found = Process.GetProcessesByName(ProgramName);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    /// <summary>The task controller talks to the app by broadcast on the network of its settings, 192.168.5 until told. AgIO
    /// tells it on a computer; for the one inside the app it is written before the start, when this device isn't on that network.</summary>
    public static void SetSubnet(string folder, IReadOnlyList<IPAddress> addresses)
    {
        var file = Path.Combine(folder, "settings.json");
        try
        {
            JsonObject? kept = null;
            try { if (File.Exists(file)) kept = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; } catch (JsonException) { }
            kept ??= new JsonObject();
            int[] now = { 192, 168, 5 };
            if (kept["subnet"] is JsonArray { Count: 3 } a) for (int i = 0; i < 3; i++) if (a[i] is JsonValue v && v.TryGetValue(out int n)) now[i] = n;
            var ours = addresses.Select(x => x.GetAddressBytes()).ToList();
            if (ours.Count == 0 || ours.Any(b => b[0] == now[0] && b[1] == now[1] && b[2] == now[2])) return;
            kept["subnet"] = new JsonArray((int)ours[0][0], (int)ours[0][1], (int)ours[0][2]);
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, kept.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Debug.WriteLine($"[TaskController] {ex.Message}"); }
    }

    // Cable and Wi-Fi: private addresses, not the phone network's or a VPN's.
    private static List<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus != OperationalStatus.Down && !new[] { "lo", "rmnet", "ccmni", "tun", "ppp", "dummy", "p2p" }.Any(x => n.Name.StartsWith(x, StringComparison.Ordinal)))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)
                .Where(x => x.AddressFamily == AddressFamily.InterNetwork && x.GetAddressBytes() is var b
                    && (b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and < 32))).ToList();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { return new(); }
    }

    private static string? FindProgram(Settings s)
    {
        if (s.Program.Length > 0) return File.Exists(s.Program) ? s.Program : null;
        if (Bundled is { } bundled) return File.Exists(bundled) ? bundled : null;
        var exe = OperatingSystem.IsWindows() ? ProgramName + ".exe" : ProgramName;
        var folders = new List<string> { Path.Combine(AppContext.BaseDirectory, ProgramName), AppContext.BaseDirectory };
        if (OperatingSystem.IsWindows())
            foreach (var v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
                if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } root) folders.Add(Path.Combine(root, ProgramName));
        return folders.SelectMany(f => new[] { Path.Combine(f, "bin", exe), Path.Combine(f, exe) }).FirstOrDefault(File.Exists);
    }

    /// <summary>Says hello to the box's ISOBridge and goodbye again: ok, nobridge (no answer) or full.</summary>
    public static string AskBridge(string address, int port = BridgePort)
    {
        if (!IPAddress.TryParse(address, out var ip)) return "nobridge";
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ReceiveTimeout = 400;
            udp.Connect(ip, port);
            var hello = new byte[28];
            hello[0] = (byte)'A'; hello[1] = (byte)'C'; hello[2] = 1; hello[3] = 2; hello[8] = 1;
            "AgOpenWeb"u8.CopyTo(hello.AsSpan(12));
            for (int i = 0; i < 3; i++)
            {
                hello[4] = (byte)i;
                udp.Send(hello);
                long until = Environment.TickCount64 + 400;
                while (Environment.TickCount64 < until)
                {
                    byte[] r;
                    try { IPEndPoint? from = null; r = udp.Receive(ref from); }
                    catch (SocketException) { break; } // nothing, or the port is closed
                    if (r.Length < 9 || r[0] != 'A' || r[1] != 'C' || r[3] != 3) continue; // bus frames
                    udp.Send(new byte[] { (byte)'A', (byte)'C', 1, 5, 3, 0, 0, 0 });
                    return r[8] == 0xFF ? "full" : "ok";
                }
            }
        }
        catch (SocketException) { } // no network
        return "nobridge";
    }

    /// <summary><c>tcrun.auto|0 or 1</c>, <c>tcrun.address|192.168.5.126</c>. Both take effect at once.</summary>
    public void Command(string cmd, string arg)
    {
        Process? old = null;
        lock (_lock)
        {
            var s = _settings;
            if (cmd == "tcrun.auto") s = s with { Auto = arg == "1" };
            else if (cmd == "tcrun.address" && IPAddress.TryParse(arg.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
                && arg.Trim() == ip.ToString()) s = s with { Channel = ip.ToString() };
            if (s == _settings) return;
            if (!s.Auto || s.Channel != _settings.Channel) { old = _ours; _ours = null; }
            _settings = s; _next = 0; _failures = 0;
            Save();
        }
        if (old != null) End(old);
    }

    public string StateJson()
    {
        lock (_lock) return JsonSerializer.Serialize(new { state = _state, auto = _settings.Auto, address = _settings.Channel, bridge = _settings.Adapter == Bridge, shared = ViaTerminal(_settings), ours = _ours != null });
    }

    // Closed as AgIO does it (its window is told to), and ended if it doesn't.
    private static void End(Process p)
    {
        try
        {
            if (!p.HasExited && !(OperatingSystem.IsWindows() && p.CloseMainWindow() && p.WaitForExit(3000))) p.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
        finally { p.Dispose(); }
    }

    public void Dispose()
    {
        Process? ours;
        lock (_lock) { _stopped = true; ours = _ours; _ours = null; }
        _timer?.Dispose();
        if (ours != null) End(ours);
    }

    private Settings Read()
    {
        try { if (File.Exists(_file)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(_file)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine($"[TaskController] {ex.Message}"); }
    }
}
