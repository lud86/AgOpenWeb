// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Isobus;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.VirtualTerminal;

/// <summary>
/// What this fork adds to the terminal (lud86): joysticks (AUX-N) with the assignments kept, the keys the operator said
/// take a long press, and the address kept from one start to the next. The joysticks need the native library of
/// Native/isoshim; with SharpIsoTerm's own there is never an "aux" message, and nothing here does anything.
/// </summary>
public sealed partial class VirtualTerminalService
{
#if IOS
    private const string Native = "__Internal";
#else
    private const string Native = "isoshim";
#endif
    [DllImport(Native)] private static extern int isoshim_aux_assign(int terminal, ulong implement, ushort function, ulong unit, ushort input, int store);
    [DllImport(Native)] private static extern int isoshim_aux_learn(int terminal, int on);

    private const int LearnMs = 6000; // the page asks again every 2 s: gone, the joysticks work again
    private readonly object _extras = new();
    private JsonElement? _aux; // the last "aux" message
    private AuxMemory? _joysticks;
    private Timer? _extraTimer;
    private long _learnUntil = long.MinValue / 2;
    private bool _learns;
    private readonly HashSet<string> _longKeys = new();

    private static string InData(string name) => Path.Combine(AppDataRoot.Documents, name);
    private static string LongKeysFile => InData("isobus-long-keys.txt");
    private static string AddressFile => InData("isobus-vt-address.txt");

    private void StartExtras()
    {
        lock (_extras)
        {
            _joysticks = new AuxMemory(InData("isobus-joysticks.txt"));
            try { if (File.Exists(LongKeysFile)) _longKeys.UnionWith(File.ReadAllLines(LongKeysFile)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log?.LogWarning("VT long keys: {Error}", e.Message); }
            _extraTimer = new Timer(_ => StepExtras(), null, 500, 500);
        }
        PublishLongKeys();
    }

    private void StopExtras() { lock (_extras) { _extraTimer?.Dispose(); _extraTimer = null; } }

    private static byte LastAddress()
    {
        try { if (File.Exists(AddressFile) && byte.TryParse(File.ReadAllText(AddressFile), NumberStyles.None, CultureInfo.InvariantCulture, out byte at) && at is > 0 and < 248) return at; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return 0;
    }

    private void KeepAddress(int at)
    {
        _log?.LogInformation("VT address {Address}", at);
        if (at == LastAddress()) return;
        try { File.WriteAllText(AddressFile, at.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // On the terminals' thread.
    private void HeardExtras(string json)
    {
        if (!json.StartsWith("{\"type\":\"aux\"", StringComparison.Ordinal)) return;
        using var doc = JsonDocument.Parse(json);
        var aux = doc.RootElement.Clone();
        lock (_extras) _aux = aux;
    }

    // Learn mode ends with its page; assignments made before are given back.
    private void StepExtras()
    {
        try
        {
            List<AuxMemory.Item> due;
            lock (_extras)
            {
                long now = Environment.TickCount64;
                if (_learns && now > _learnUntil) { _learns = false; Learn(false); }
                due = _joysticks?.Due(_aux, now) ?? new();
            }
            foreach (var i in due)
                Call(0, vt => vt.InvokeAsync(() => isoshim_aux_assign(0, i.Implement, i.Function, i.Unit, i.Input, 0)),
                    result => _log?.LogInformation("Joystick assignment given back: {Implement:X16} {Function}: {Result}", i.Implement, i.Function, result));
        }
        catch (Exception e) { _log?.LogWarning(e, "VT joysticks"); }
    }

    private void Learn(bool on) => Call(0, vt => vt.InvokeAsync(() => isoshim_aux_learn(0, on ? 1 : 0)));

    public void Extra(string command, string argument)
    {
        switch (command)
        {
            case "vt.learn": // "1": the joysticks only say which button moves, and work nothing; again every 2 s
                lock (_extras)
                {
                    bool on = argument == "1";
                    _learnUntil = Environment.TickCount64 + LearnMs;
                    if (on != _learns) { _learns = on; Learn(on); }
                }
                return;
            case "vt.assign": // "implement,function,unit,input": NAMEs in hex; unit 0: none
                var a = argument.Split(',');
                if (a.Length != 4 || !AuxMemory.TryName(a[0], out ulong implement) || !ushort.TryParse(a[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort function)
                    || !AuxMemory.TryName(a[2], out ulong unit) || !ushort.TryParse(a[3], NumberStyles.None, CultureInfo.InvariantCulture, out ushort input)) return;
                Call(0, vt => vt.InvokeAsync(() => isoshim_aux_assign(0, implement, function, unit, unit == 0 ? (ushort)0xFFFF : input, 1)), result =>
                {
                    if (result == 1) lock (_extras) _joysticks?.Set(implement, function, unit, input);
                    _log?.LogInformation("Joystick: {Implement:X16} {Function} <- {Unit:X16} {Input}: {Result}", implement, function, unit, input, result);
                    Message?.Invoke(0, string.Create(CultureInfo.InvariantCulture, $"{{\"type\":\"auxResult\",\"result\":{result}}}"));
                });
                return;
            case "vt.longkey" when argument.Length is > 1 and < 4000: // "+key" or "-key"; "-*": none
                lock (_extras)
                {
                    if (argument == "-*") _longKeys.Clear();
                    else if (argument[0] == '+') _longKeys.Add(argument[1..].ReplaceLineEndings(" "));
                    else _longKeys.Remove(argument[1..]);
                    try { File.WriteAllLines(LongKeysFile, _longKeys); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log?.LogWarning("VT long keys: {Error}", e.Message); }
                }
                PublishLongKeys();
                return;
        }
    }

    private void PublishLongKeys()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject(); w.WriteString("type", "longKeys"); w.WriteStartArray("list");
            lock (_extras) foreach (var k in _longKeys) w.WriteStringValue(k);
            w.WriteEndArray(); w.WriteEndObject();
        }
        Message?.Invoke(-1, System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }
}
