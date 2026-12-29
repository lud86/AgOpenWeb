// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.RateMap;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.RemoteWiring;

/// <summary>Joins the rate map (lud86 fork) to the GPS cycle and the web server: the state goes to every
/// screen when it changes, looked at four times a second.</summary>
internal static class RateMapRemote
{
    private static RateMapService? _service;
    private static AppliedMapService? _applied;

    public static void Start(RemoteServerHost server, IServiceProvider services)
    {
        var map = new RateMapService(services.GetRequiredService<IUdpCommunicationService>(), services.GetRequiredService<IFieldService>());
        _service = map;
        var pipeline = services.GetRequiredService<IGpsPipelineService>();
        // What was applied: beside the job's worked area.
        var fields = services.GetRequiredService<IFieldService>();
        var jobs = services.GetRequiredService<IJobService>();
        var store = services.GetRequiredService<ConfigurationStore>();
        var sections = services.GetRequiredService<ISectionControlService>();
        var applied = new AppliedMapService(
            () => fields.ActiveField is { DirectoryPath.Length: > 0 } f
                ? (jobs.ActiveJob is { TaskName.Length: > 0 } j ? JobJsonService.JobDirectory(f.DirectoryPath, j.TaskName) : f.DirectoryPath, f.DirectoryPath, new Wgs84(f.Origin.Latitude, f.Origin.Longitude))
                : (null, null, default),
            () => { var (pool, address) = IsobusToolRemote.InUse(); return (pool, address, store.ActiveToolProfileName); }, map.Asked, AppDataRoot.Documents);
        _applied = applied;
        EventHandler<AgOpenWeb.Models.Job.Job?> onJob = (_, _) => applied.Changed();
        EventHandler<Field?> onField = (_, _) => applied.Changed();
        jobs.ActiveJobChanged += onJob;
        fields.ActiveFieldChanged += onField;
        Action<AgOpenWeb.Models.State.GpsCycleResult> onCycle = r =>
        {
            map.SetPosition(r.GpsValid, r.ToolEasting, r.ToolNorthing);
            var at = r.GpsValid ? new AppliedMapService.Place[store.NumSections] : Array.Empty<AppliedMapService.Place>();
            var tool = new Vec3(r.ToolEasting, r.ToolNorthing, r.ToolHeadingRadians);
            var states = sections.SectionStates;
            for (int i = 0; i < at.Length && i < states.Count; i++)
            {
                var (left, right) = sections.GetSectionWorkPosition(i, tool, tool.Heading);
                at[i] = new AppliedMapService.Place(states[i].IsMappingOn, left, right);
            }
            applied.Step(at, r.Speed * 3.6);
        };
        pipeline.CycleCompleted += onCycle;
        server.RateMap = new RateMapHooks(map.StateJson, map.ZonesJson, map.Import);
        server.Applied = new AppliedHooks(applied.StateJson, applied.Strips);
        map.Start();
        applied.Start();

        string sent = "", sentApplied = "";
        int turn = 0;
        int busy = 0;
        var timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return;
            try
            {
                var state = map.StateJson();
                if (state != sent) { sent = state; server.BroadcastRateMap(state); }
                if (++turn % 4 != 0) return;
                state = applied.StateJson();
                if (state != sentApplied) { sentApplied = state; server.BroadcastApplied(state); }
            }
            finally { Volatile.Write(ref busy, 0); }
        }, null, 250, 250);
        server.Stopped += () =>
        {
            timer.Dispose();
            pipeline.CycleCompleted -= onCycle;
            map.Dispose();
            jobs.ActiveJobChanged -= onJob;
            fields.ActiveFieldChanged -= onField;
            applied.Dispose();
            if (_applied == applied) _applied = null;
            if (_service == map) _service = null;
        };
    }

    public static void Command(string cmd, string arg)
    {
        if (cmd.StartsWith("applied.", StringComparison.Ordinal)) _applied?.Command(cmd, arg); else _service?.Command(cmd, arg);
    }

    /// <summary>The operator cleared the worked area.</summary>
    public static void Cleared() => _applied?.PutAway();
}
