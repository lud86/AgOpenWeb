// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// Turns the app's sections into the ISOBUS implement's (lud86 fork) in PGN 229 to the modules, for an implement whose
/// own sections lie over each other or in another order (<see cref="ImplementLayout.Map"/>): one is on when any of its
/// strips is. Without a map the bits go as they are. Threads: set by <see cref="IsobusToolService"/>'s timer, read by the
/// 100 Hz control tick; the array is replaced whole and never written to.
/// </summary>
public static class IsobusSectionMap
{
    private static volatile ulong[]? _map;

    public static void Set(ulong[]? map) => _map = map;

    public static ulong Apply(ulong sections)
    {
        if (_map is not { } map) return sections;
        ulong implement = 0;
        for (int i = 0; i < map.Length; i++) if ((sections & map[i]) != 0) implement |= 1UL << i;
        return implement;
    }
}
