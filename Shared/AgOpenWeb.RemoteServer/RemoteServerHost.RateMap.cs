// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace AgOpenWeb.RemoteServer;

/// <summary>What the server needs of the rate map (lud86 fork): its state, a doser's zones to draw, and
/// taking files in for a doser.</summary>
public sealed record RateMapHooks(Func<string> State, Func<string, string> Zones,
    Func<string, IReadOnlyList<(string Name, byte[] Bytes)>, string> Import);

public partial class RemoteServerHost
{
    private const int MaxRateMapBytes = 60 * 1024 * 1024;

    /// <summary>Set by the wiring; null in a host without it.</summary>
    public RateMapHooks? RateMap { get; set; }

    public void BroadcastRateMap(string json) => _ = _ws?.BroadcastAsync(WireCodec.EncodeRateMap(json));

    private void MapRateMap(SimpleWebServer server, ControlAuthority authority)
    {
        var noStore = new[] { ("Cache-Control", "no-store") };
        server.MapGetPrefix("/ratemap/zones/", key => RateMap is { } r
            ? SimpleWebServer.Response.Text(r.Zones(key), "application/json", noStore) : SimpleWebServer.Response.NotFound);
        // The files picked, in one body: for each, its name and its bytes, both behind a u32 length.
        // Only the screen holding control may change the map, like every other change (#397).
        server.MapPost("/ratemap/import", MaxRateMapBytes, req => Task.Run(() =>
        {
            if (!req.Query.TryGetValue("client", out var id) || !Guid.TryParse(id, out var client) || !authority.HoldsFresh(client))
                return new SimpleWebServer.Response(403, "text/plain", "view only"u8.ToArray());
            if (RateMap is not { } r) return SimpleWebServer.Response.NotFound;
            return SimpleWebServer.Response.Text(Files(req.Body) is { } files ? r.Import(req.Query.TryGetValue("key", out var key) ? key : "", files) : "damaged", "text/plain", noStore);
        }));
    }

    private static List<(string, byte[])>? Files(byte[] body)
    {
        var files = new List<(string, byte[])>();
        int at = 0;
        byte[]? Next()
        {
            if (body.Length - at < 4) return null;
            uint n = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));
            at += 4;
            if (n > body.Length - at) return null;
            at += (int)n;
            return body[(at - (int)n)..at];
        }
        while (at < body.Length)
        {
            if (Next() is not { } name || Next() is not { } bytes) return null;
            files.Add((Encoding.UTF8.GetString(name), bytes));
        }
        return files;
    }
}
