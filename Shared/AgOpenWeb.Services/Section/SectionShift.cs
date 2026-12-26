// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Section;

/// <summary>
/// How far each section works ahead of the tool (m; behind is negative), for a tool whose sections aren't in one line
/// (lud86 fork): the curve of a fertiliser spreader's pattern, 15 to 21 m behind it. Section control judges and maps each
/// section there; the tool itself, its turns and its lift stay where they are. Null: all in line, as ever. Threads: set
/// by the ISOBUS tool's timer, read by the control tick; the array is replaced whole and never written to.
/// </summary>
public static class SectionShift
{
    private static volatile double[]? _ahead;

    public static double[]? Ahead => _ahead;
    public static void Set(double[]? ahead) => _ahead = ahead;

    private static volatile (double Left, double Right)[]? _edges;

    /// <summary>The sections' edges (m from the tool's middle, + right) while the implement works wider or narrower on one
    /// side, a spreader along a border; null: the tool's own. The distance between passes stays the tool's.</summary>
    public static (double Left, double Right)[]? Edges => _edges;
    public static void SetEdges((double Left, double Right)[]? edges)
    {
        if (edges != null && _edges is { } had && had.AsSpan().SequenceEqual(edges)) return;
        _edges = edges;
    }

    public static double Of(int section) => _ahead is { } a && section < a.Length ? a[section] : 0;
}
