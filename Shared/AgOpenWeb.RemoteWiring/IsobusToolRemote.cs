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

    public static void Start(RemoteServerHost server, IServiceProvider services, MainViewModel vm)
    {
        var ui = services.GetRequiredService<IUiDispatcher>();
        var tool = new IsobusToolService(services.GetRequiredService<IUdpCommunicationService>(), services.GetRequiredService<IToolProfileService>(),
            services.GetRequiredService<IConfigurationService>(), services.GetRequiredService<ConfigurationStore>(),
            () => vm.IsAutoSteerEngaged || vm.IsSectionMasterOn || vm.IsManualSectionMode ? IsobusToolService.Activity.Working
                : vm.IsFieldOpen ? IsobusToolService.Activity.FieldOpen : IsobusToolService.Activity.Idle,
            work => ui.Post(work), AppDataRoot.Documents);
        _service = tool;
        server.IsobusTool = tool.StateJson;
        tool.Start();

        string sent = "";
        int busy = 0;
        var timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return;
            try
            {
                var state = tool.StateJson();
                if (state != sent) { sent = state; server.BroadcastIsobusTool(state); }
            }
            finally { Volatile.Write(ref busy, 0); }
        }, null, 500, 500);
        server.Stopped += () =>
        {
            timer.Dispose();
            tool.Dispose();
            if (_service == tool) _service = null;
        };
    }

    public static void Command(string cmd) => _service?.Command(cmd);

    /// <summary>After the picker's <c>profile.rename</c> (kind, old and new name, tab-separated) went through.</summary>
    public static void Renamed(string arg)
    {
        var a = arg.Split('\t');
        if (a.Length == 3 && a[0] == "tool") _service?.Renamed(a[1], a[2].Trim());
    }
}
