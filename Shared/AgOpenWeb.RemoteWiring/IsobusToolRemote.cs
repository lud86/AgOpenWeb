// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using AgOpenWeb.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.RemoteWiring;

/// <summary>Joins the ISOBUS implement's tool (lud86 fork) to the settings and the screens.</summary>
internal static class IsobusToolRemote
{
    private static IsobusToolService? _service;
    private static TaskControllerLauncher? _launcher;
    private static IAutoSteerService? _steer;

    public static void Start(RemoteServerHost server, IServiceProvider services, MainViewModel vm)
    {
        var ui = services.GetRequiredService<IUiDispatcher>();
        var tool = new IsobusToolService(services.GetRequiredService<IUdpCommunicationService>(), services.GetRequiredService<IToolProfileService>(),
            services.GetRequiredService<IConfigurationService>(), services.GetRequiredService<ConfigurationStore>(),
            () => vm.IsAutoSteerEngaged || vm.IsSectionMasterOn || vm.IsManualSectionMode ? IsobusToolService.Activity.Working
                : vm.IsFieldOpen ? IsobusToolService.Activity.FieldOpen : IsobusToolService.Activity.Idle,
            work => ui.Post(work), AppDataRoot.Documents);
        _service = tool;
        _steer = services.GetRequiredService<IAutoSteerService>();
        // The tank that works through this tool's rows: a planter known from the bus must be there for it to run.
        var tank = services.GetRequiredService<AssociatedToolService>();
        tank.IsImplementTool = tool.IsImplementTool;
        var isobus = services.GetRequiredService<IIsobusTaskControllerService>();
        // A computer's work; on Android only the program inside the app can be run.
        var launcher = OperatingSystem.IsWindows() || (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid()) || TaskControllerLauncher.Bundled != null
            ? new TaskControllerLauncher(AppDataRoot.Documents, () => isobus.Status.IsAlive) : null;
        _launcher = launcher;
        string State() => tool.StateJson()[..^1] + ",\"tank\":" + tank.StateJson() + (launcher == null ? "" : ",\"run\":" + launcher.StateJson()) + "}";
        server.IsobusTool = State;
        tool.Start();
        launcher?.Start();

        string sent = "";
        int busy = 0;
        var timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return;
            try
            {
                var state = State();
                if (state != sent) { sent = state; server.BroadcastIsobusTool(state); }
            }
            finally { Volatile.Write(ref busy, 0); }
        }, null, 500, 500);
        server.Stopped += () =>
        {
            timer.Dispose();
            tank.IsImplementTool = null;
            tool.Dispose();
            launcher?.Dispose();
            LocalIsoBridge.Shared.Dispose();
            if (_launcher == launcher) _launcher = null;
            if (_service == tool) _service = null;
        };
    }

    /// <summary>The implement whose tool is in use, its address on the bus and the tool's name.</summary>
    public static (ImplementPool? Pool, byte? Address) InUse() => _service is { } s && s.InUsePool is { } p ? (p, s.Said.AddressOf(p)) : (null, null);

    public static void Command(string cmd, string arg)
    {
        if (cmd == "tank.widths") _steer?.ResendLoopbackSectionWidths();
        else if (cmd.StartsWith("tcrun.", StringComparison.Ordinal)) _launcher?.Command(cmd, arg); else _service?.Command(cmd);
    }

    /// <summary>After the picker's <c>profile.rename</c> (kind, old and new name, tab-separated) went through.</summary>
    public static void Renamed(string arg)
    {
        var a = arg.Split('\t');
        if (a.Length == 3 && a[0] == "tool") _service?.Renamed(a[1], a[2].Trim());
    }
}
