// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// A second tool that works through the one in use, such as a liquid fertiliser tank in front that feeds the row units of
/// a planter (lud86 fork, as in AgOpenGPS-ISOBridge): one section over the whole width, on from the first row that opens
/// to the last one that closes, with its own times. It is saved with the tool (<see cref="ToolConfig.AssociatedCommand"/>).
/// An ISOBUS tank gets it through AOG-TaskController (PGN 225, 0xE1); RateController gets the tool's section messages with
/// this one section in place of the rows. The rows themselves, and the map, aren't changed by it.
/// <para>Threads: <see cref="Tick"/> runs at the end of the 100 Hz control tick and owns the decision;
/// <see cref="OnData"/> on UDP's receive thread writes what the tank says; the GPS cycle
/// (<see cref="ForRateController"/>) and the web timer (<see cref="StateJson"/>) read. All of it is under one lock, held
/// for a moment and never while section control is asked or a message is sent.</para>
/// </summary>
public sealed class AssociatedToolService : IDisposable
{
    private const int DecideTicks = 5, KeepaliveTicks = 10, IdleTicks = 50; // of 10 ms: 20 a second, 10 and 2

    private readonly object _lock = new();
    private readonly AssociatedSection _state = new();
    private readonly IUdpCommunicationService _udp;
    private readonly ISectionControlService _sections;
    private readonly IIsobusTaskControllerService _taskController;
    private readonly ConfigurationStore _store;
    private readonly Func<long> _now;
    private string? _isobusTool; // the tool an implement was there for
    private int _ticks, _sinceSent;

    public AssociatedToolService(IUdpCommunicationService udp, ISectionControlService sections, IIsobusTaskControllerService taskController, ConfigurationStore store)
        : this(udp, sections, taskController, store, () => Environment.TickCount64) { }

    internal AssociatedToolService(IUdpCommunicationService udp, ISectionControlService sections, IIsobusTaskControllerService taskController,
        ConfigurationStore store, Func<long> now)
    {
        _udp = udp; _sections = sections; _taskController = taskController; _store = store; _now = now;
        _udp.DataReceived += OnData;
    }

    public void Dispose() => _udp.DataReceived -= OnData;

    /// <summary>Whether a tool was made for an ISOBUS implement; set once at the start, null in a host without that.</summary>
    public Func<string, bool>? IsImplementTool { get; set; }

    private int Mode => _store.Tool.AssociatedCommand;
    // The task controller takes the implement with one section for the tank: not when that is the tool itself.
    private bool IsSent => Mode == ToolConfig.IsobusTank && _store.NumSections > 1;

    /// <summary>The tank's section is asked to be on.</summary>
    public bool IsOn { get { lock (_lock) return Mode != ToolConfig.NoTank && _state.IsOn; } }

    private void OnData(object? sender, UdpDataReceivedEventArgs e)
    {
        if (e.PGN != AssociatedSection.Pgn) return;
        lock (_lock) _state.Heard(e.Data, _now());
    }

    /// <summary>At the end of every control tick, after the rows' own messages.</summary>
    public void Tick(bool fieldOpen)
    {
        if (Mode == ToolConfig.NoTank || !fieldOpen)
        {
            lock (_lock) _state.Stop();
            _ticks = 0;
            // Without a field too: the task controller must know which implement is the tank before one is open.
            if (IsSent) Send(IdleTicks);
            return;
        }
        if (_ticks++ % DecideTicks == 0)
        {
            double on = _store.Tool.AssociatedOn;
            bool isAsked = _sections.IsAnyRowNeeded(on, _store.Tool.AssociatedOff);
            var planter = Planter();
            lock (_lock)
            {
                bool was = _state.IsOn;
                if (_state.Update(isAsked, on, planter, _now()) != was) _sinceSent = KeepaliveTicks; // at once
            }
        }
        if (IsSent) Send(KeepaliveTicks);
    }

    private void Send(int every)
    {
        byte[] pgn;
        lock (_lock)
        {
            bool isOffPending = every == IdleTicks && _wasOn;
            if (++_sinceSent < every && !isOffPending) return;
            _sinceSent = 0;
            _wasOn = _state.IsOn;
            pgn = _state.Pack();
        }
        _udp.SendToModules(pgn);
    }
    private bool _wasOn; // what was sent last

    private AssociatedSection.Planter Planter()
    {
        var bus = _taskController.Status;
        string tool = _store.ActiveToolProfileName;
        // One section is the tank itself, reported until the task controller knows that it is one.
        bool isConnected = bus.IsAlive && bus.SectionCount > (Mode == ToolConfig.IsobusTank ? 1 : 0);
        // Seen on the bus since this tool was taken, or known as an implement's tool.
        if (isConnected) _isobusTool = tool;
        return new AssociatedSection.Planter
        {
            IsConnected = isConnected,
            IsIsobus = _isobusTool == tool || (bus.IsAlive && IsImplementTool?.Invoke(tool) == true),
            IsAutomatic = bus.SectionControlEnabled,
            IsAnyRowOpen = isConnected && bus.ReportedSections != 0,
        };
    }

    /// <summary>A message for the rate controllers with one section in place of the rows, or null to send it as it is.</summary>
    public byte[]? ForRateController(byte[] pgn) => Mode == ToolConfig.RateControllerTank ? AssociatedSection.ForOneSection(pgn, IsOn, _store.ActualToolWidth) : null;

    /// <summary>RateController's switches (its PGN 234 has no source) are for the fertiliser alone, which it switches
    /// itself: the rows don't follow them.</summary>
    public bool IsOwnSwitch(byte[] pgn) => Mode == ToolConfig.RateControllerTank && pgn[2] == 0;

    /// <summary>For the screens.</summary>
    public string StateJson()
    {
        lock (_lock)
        {
            long now = _now();
            static string B(bool b) => b ? "true" : "false";
            return string.Create(CultureInfo.InvariantCulture,
                $"{{\"mode\":{Mode},\"on\":{B(Mode != ToolConfig.NoTank && _state.IsOn)},\"why\":\"{_state.Why}\",\"rows\":{B(_store.NumSections > 1)},\"width\":{Math.Round(_store.ActualToolWidth, 2)},\"answered\":{B(_state.IsAnswered(now))},\"connected\":{B(_state.IsTankConnected(now))},\"auto\":{B(_state.IsTankAutomatic(now))},\"working\":{B(_state.IsTankWorking(now))}}}");
        }
    }
}
