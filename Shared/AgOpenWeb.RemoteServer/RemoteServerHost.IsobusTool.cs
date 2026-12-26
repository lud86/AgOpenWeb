// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.RemoteServer;

public partial class RemoteServerHost
{
    /// <summary>The ISOBUS implement and its tool (lud86 fork), as JSON; set by the wiring, null in a host without it.</summary>
    public Func<string>? IsobusTool { get; set; }

    public void BroadcastIsobusTool(string json) => _ = _ws?.BroadcastAsync(WireCodec.EncodeForkJson(201, json));
}
