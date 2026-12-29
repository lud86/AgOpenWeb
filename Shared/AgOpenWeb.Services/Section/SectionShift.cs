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
    // Both together, so that no reader takes the one of a fertiliser with the other of the next.
    private static volatile Tuple<double[], double[]?>? _where;

    public static double[]? Ahead => _where?.Item1;
    public static void Set(double[]? ahead, double[]? opens = null) => _where = ahead == null ? null : Tuple.Create(ahead, opens);

    private static volatile (double Left, double Right)[]? _edges;

    /// <summary>The sections' edges (m from the tool's middle, + right) while the implement works wider or narrower on one
    /// side, a spreader along a border; null: the tool's own. The distance between passes stays the tool's.</summary>
    public static (double Left, double Right)[]? Edges => _edges;
    public static void SetEdges((double Left, double Right)[]? edges)
    {
        if (edges != null && _edges is { } had && had.AsSpan().SequenceEqual(edges)) return;
        _edges = edges;
    }

    private static volatile Tuple<double, double>? _times;

    /// <summary>A spreader's own lines: it opens a section where this says, and closes it on <see cref="Ahead"/>. Null: one
    /// line for both.</summary>
    public static double[]? Opens => _where?.Item2;

    /// <summary>The times in s that its sections take to open and to close, as the implement says them, corrected; they take
    /// the place of the tool's look ahead. Null: the tool's settings.</summary>
    public static (double On, double Off)? Times => _times is { } t ? (t.Item1, t.Item2) : null;
    public static void SetTimes((double On, double Off)? times)
    {
        if (times == Times) return;
        _times = times is { } t ? Tuple.Create(t.On, t.Off) : null;
    }

    /// <summary>Where a section opens; null when it opens where it closes.</summary>
    public static double? OpenOf(int section) => Opens is { } o && section < o.Length ? o[section] : null;

    public static double Of(int section) => Ahead is { } a && section < a.Length ? a[section] : 0;
}
