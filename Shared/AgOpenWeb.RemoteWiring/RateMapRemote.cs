// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.RateMap;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.RemoteWiring;

/// <summary>Joins the rate map (lud86 fork) to the GPS cycle and the web server: the state goes to every
/// screen when it changes, looked at four times a second.</summary>
internal static class RateMapRemote
{
    private static RateMapService? _service;

    public static void Start(RemoteServerHost server, IServiceProvider services)
    {
        var map = new RateMapService(services.GetRequiredService<IUdpCommunicationService>(), services.GetRequiredService<IFieldService>());
        _service = map;
        var pipeline = services.GetRequiredService<IGpsPipelineService>();
        Action<AgOpenWeb.Models.State.GpsCycleResult> onCycle = r => map.SetPosition(r.GpsValid, r.ToolEasting, r.ToolNorthing);
        pipeline.CycleCompleted += onCycle;
        server.RateMap = new RateMapHooks(map.StateJson, map.ZonesJson, map.Import);
        map.Start();

        string sent = "";
        int busy = 0;
        var timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return;
            try
            {
                var state = map.StateJson();
                if (state != sent) { sent = state; server.BroadcastRateMap(state); }
            }
            finally { Volatile.Write(ref busy, 0); }
        }, null, 250, 250);
        server.Stopped += () =>
        {
            timer.Dispose();
            pipeline.CycleCompleted -= onCycle;
            map.Dispose();
            if (_service == map) _service = null;
        };
    }

    public static void Command(string cmd, string arg) => _service?.Command(cmd, arg);
}
