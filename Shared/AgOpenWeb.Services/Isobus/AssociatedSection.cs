// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// The one section of a tool that works through another one's: a liquid fertiliser tank that feeds the row units of a
/// planter. It is on from the first row that opens to the last one that closes, ahead of them by its own times. It must
/// not run when the planter doesn't work: this holds what the planter says against what is asked of it (lud86 fork, as in
/// AgOpenGPS-ISOBridge). No threads of its own: <see cref="AssociatedToolService"/> keeps it under its lock.
/// </summary>
public sealed class AssociatedSection
{
    /// <summary>Its PGN: from the app (0x7F) what is asked, from AOG-TaskController (0x80) what the tank does.</summary>
    public const byte Pgn = 0xE1;

    public enum Reason { None, NotAsked, PlanterOff, PlanterGone }

    // The implement reports its rows some moments after they were asked, and a tank opens before them.
    private const long ReportMs = 1000, StartMs = 500, GoneMs = 1500, AliveMs = 2000;
    private const long Never = -1L << 40;

    private long _askedSince = Never, _openAt = Never, _thereAt = Never, _heardAt = Never;
    private bool _wasAsked, _isConnected, _isAutomatic, _isWorking;

    public bool IsOn { get; private set; }
    /// <summary>Why it is off.</summary>
    public Reason Why { get; private set; } = Reason.NotAsked;

    /// <summary>What the planter is, on the ISOBUS.</summary>
    public struct Planter
    {
        /// <summary>It is an ISOBUS implement (else its state isn't known, and only what is asked counts).</summary>
        public bool IsIsobus;
        public bool IsConnected;
        /// <summary>The task controller switches its rows; else the operator does, on the planter.</summary>
        public bool IsAutomatic;
        public bool IsAnyRowOpen;
    }

    /// <summary>Every time the sections are decided. isAsked: a row is needed within the tank's own times.</summary>
    public bool Update(bool isAsked, double secondsAhead, Planter planter, long now)
    {
        if (isAsked && !_wasAsked) _askedSince = now;
        _wasAsked = isAsked;
        if (planter.IsConnected)
        {
            _thereAt = now;
            if (planter.IsAnyRowOpen) _openAt = now;
        }

        if (planter.IsIsobus && now - _thereAt > GoneMs) return Set(false, Reason.PlanterGone);
        if (planter.IsIsobus && planter.IsConnected && !planter.IsAutomatic) return Set(planter.IsAnyRowOpen, Reason.PlanterOff);
        if (!isAsked) return Set(false, Reason.NotAsked);
        if (planter.IsIsobus)
        {
            // Lifted, or all rows cut by hand on it.
            long expected = _askedSince + StartMs + (long)(secondsAhead * 1000);
            if (now - Math.Max(_openAt, expected) > ReportMs) return Set(false, Reason.PlanterOff);
        }
        return Set(true, Reason.None);
    }

    /// <summary>No field is open.</summary>
    public void Stop()
    {
        _wasAsked = false;
        Set(false, Reason.NotAsked);
    }

    private bool Set(bool isOn, Reason why)
    {
        Why = isOn ? Reason.None : why;
        return IsOn = isOn;
    }

    // ---- The ISOBUS tank, through AOG-TaskController ----

    /// <summary>The message to the task controller.</summary>
    public byte[] Pack() => WithSum(new byte[] { 0x80, 0x81, 0x7F, Pgn, 1, (byte)(IsOn ? 3 : 1), 0 });

    public void Heard(byte[] data, long now)
    {
        if (data.Length < 7 || data[2] != 0x80 || data[3] != Pgn || data[4] < 1) return;
        _heardAt = now;
        _isConnected = (data[5] & 1) != 0;
        _isAutomatic = (data[5] & 2) != 0;
        _isWorking = (data[5] & 4) != 0;
    }

    /// <summary>The task controller knows this message.</summary>
    public bool IsAnswered(long now) => now - _heardAt < AliveMs;
    public bool IsTankConnected(long now) => IsAnswered(now) && _isConnected;
    public bool IsTankAutomatic(long now) => IsAnswered(now) && _isAutomatic;
    public bool IsTankWorking(long now) => IsAnswered(now) && _isWorking;

    // ---- RateController ----

    /// <summary>The same message with one section in place of the planter's rows, its checksum made again, or null when it holds none.</summary>
    public static byte[]? ForOneSection(byte[] pgn, bool isOn, double width)
    {
        var copy = (byte[])pgn.Clone();
        switch (pgn[3])
        {
            case 0xE5: // 229, 64 sections
                for (int i = 5; i < 13; i++) copy[i] = 0;
                copy[5] = (byte)(isOn ? 1 : 0);
                return WithSum(copy);
            case 0xFE: // 254, 16 sections
                copy[11] = (byte)(isOn ? 1 : 0);
                copy[12] = 0;
                return WithSum(copy);
            case 0xEB: // 235, the widths in cm and their number
                for (int i = 5; i < 37; i++) copy[i] = 0;
                int cm = (int)Math.Round(width * 100);
                copy[5] = (byte)cm;
                copy[6] = (byte)(cm >> 8);
                copy[37] = 1;
                return WithSum(copy);
        }
        return null;
    }

    private static byte[] WithSum(byte[] pgn)
    {
        int sum = 0;
        for (int i = 2; i < pgn.Length - 1; i++) sum += pgn[i];
        pgn[^1] = (byte)sum;
        return pgn;
    }
}
