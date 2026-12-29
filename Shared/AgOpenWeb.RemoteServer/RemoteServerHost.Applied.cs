// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.RemoteServer;

/// <summary>What the server needs of the map of what was applied (lud86 fork): its state, and its strips to draw.</summary>
public sealed record AppliedHooks(Func<string> State, Func<int, int, byte[]> Strips);

public partial class RemoteServerHost
{
    public AppliedHooks? Applied { get; set; }

    public void BroadcastApplied(string json) => _ = _ws?.BroadcastAsync(WireCodec.EncodeForkJson(202, json));

    private void MapApplied(SimpleWebServer server) =>
        // /applied/<version>-<first strip>
        server.MapGetPrefix("/applied/", key => key.Split('-') is [var v, var f] && int.TryParse(v, out int version) && int.TryParse(f, out int from) && Applied is { } a
            ? new SimpleWebServer.Response(200, "application/octet-stream", a.Strips(version, from), new[] { ("Cache-Control", "no-store") }) : SimpleWebServer.Response.NotFound);
}
