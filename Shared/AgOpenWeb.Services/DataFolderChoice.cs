// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AgOpenWeb.Services;

/// <summary>
/// The operator's choice of the folder that holds the <c>AgOpenWeb</c> data root (lud86 fork), made in
/// App Settings. Kept in a small file outside the data root, since it says where the data root is.
///
/// A choice takes effect at the next start, before any service has read a path: the data is copied
/// then (nothing is written meanwhile) and the old folder is left as it is. A target that already has
/// data is used as it is, never merged or overwritten. <c>AGOPENWEB_DATA</c> goes before the choice.
///
/// Desktop only: <see cref="ApplyAtStart"/> is what turns it on. Threads: <see cref="ApplyAtStart"/> runs
/// before the host; <see cref="Browse"/> and <see cref="Choose"/> on a worker (a slow drive must not
/// hold the host loop), one at a time under the lock; <see cref="StateJson"/> is an immutable string
/// swapped in, read from any thread.
/// </summary>
public static class DataFolderChoice
{
    private const string RootName = "AgOpenWeb";
    private const int MaxFolders = 500;
    private static readonly object _lock = new();

    private static string _file = "";
    private static string _folder = "";      // the folder in use; "" = the default (Documents)
    private static string? _pending;         // the folder for the next start; null = no change
    private static bool _missing, _locked, _hasBrowse;
    private static string _error = "", _browsePath = "";
    private static string? _browseParent;
    private static List<(string Name, string Path)> _folders = new();

    /// <summary>The folder to use in place of Documents, or null for the default.</summary>
    internal static string? Current { get; private set; }

    /// <summary>What App Settings shows, as JSON; empty where the folder can't be chosen.</summary>
    public static string StateJson { get; private set; } = "";

    /// <summary>What went wrong at start: "missing" (the chosen folder is not there), "copy", or "".</summary>
    public static string StartProblem { get; private set; } = "";

    /// <summary>Read the choice and do the copy it asks for. Call once, before anything reads
    /// <see cref="AppDataRoot.Documents"/>.</summary>
    public static void ApplyAtStart(string? choiceFile = null)
    {
        lock (_lock)
        {
            _file = choiceFile ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RootName, "data-folder.txt");
            _folder = ""; _pending = null; _missing = false; _hasBrowse = false; _error = ""; StartProblem = "";
            Current = null;
            _locked = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppDataRoot.EnvVar));
            if (!_locked)
            {
                var (folder, copyFrom, previous) = Read();
                if (copyFrom.Length > 0)
                {
                    try
                    {
                        CopyRoot(copyFrom, RootIn(folder));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        folder = previous; // stay where the data is
                        StartProblem = _error = "copy";
                    }
                    TryWrite(folder, "", "");
                }
                _folder = folder;
                if (folder.Length > 0)
                {
                    if (Directory.Exists(folder)) Current = folder;
                    else { _missing = true; StartProblem = "missing"; } // a drive not plugged in: Documents, and say so
                }
            }
            Publish();
        }
    }

    /// <summary>List the folders in <paramref name="path"/>; empty lists the drives.</summary>
    public static void Browse(string path)
    {
        lock (_lock)
        {
            if (_file.Length == 0 || _locked) return;
            _error = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    var docs = AppDataRoot.DefaultBaseDirectory();
                    _folders = new List<(string, string)> { (docs, docs) };
                    _folders.AddRange(DriveInfo.GetDrives()
                        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network && d.IsReady)
                        .Select(d => (d.Name, d.RootDirectory.FullName)));
                    _browsePath = "";
                    _browseParent = null;
                }
                else
                {
                    var dir = new DirectoryInfo(Path.GetFullPath(path));
                    _folders = dir.EnumerateDirectories("*", new EnumerationOptions
                        {
                            IgnoreInaccessible = true,
                            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                        })
                        .Take(MaxFolders).Select(d => (d.Name, d.FullName))
                        .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    _browsePath = dir.FullName;
                    _browseParent = dir.Parent?.FullName ?? "";
                }
                _hasBrowse = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _error = "notfound";
            }
            Publish();
        }
    }

    /// <summary>Use <paramref name="path"/> from the next start; empty goes back to the default.</summary>
    public static void Choose(string path)
    {
        lock (_lock)
        {
            if (_file.Length == 0 || _locked) return;
            _error = "";
            try
            {
                var folder = Normalize(path);
                var current = AppDataRoot.Documents;
                var target = RootIn(folder);
                if (SamePath(target, current))
                {
                    // Where the data is now: takes back a change not made yet.
                    if (TryWrite(folder, "", "")) { _pending = null; _folder = folder; _missing = false; }
                    else _error = "save";
                }
                else if (IsInside(target, AppContext.BaseDirectory)) _error = "program"; // replaced by an update
                else if (IsInside(target, current)) _error = "inside";
                else if (folder.Length > 0 && !Directory.Exists(folder)) _error = "notfound";
                else if (!CanWrite(folder.Length > 0 ? folder : AppDataRoot.DefaultBaseDirectory())) _error = "notwritable";
                else if (TryWrite(folder, HasData(target) ? "" : current, _missing ? "" : _folder))
                {
                    _pending = folder;
                    _hasBrowse = false;
                }
                else _error = "save";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _error = "notfound";
            }
            Publish();
        }
    }

    private static string RootIn(string folder)
        => Path.Combine(folder.Length > 0 ? folder : AppDataRoot.DefaultBaseDirectory(), RootName);

    // The data goes in <folder>/AgOpenWeb. The AgOpenWeb folder itself picked: its parent is meant.
    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        if (string.Equals(Path.GetFileName(full), RootName, StringComparison.OrdinalIgnoreCase))
            full = Path.GetDirectoryName(full) ?? full;
        return SamePath(full, AppDataRoot.DefaultBaseDirectory()) ? "" : full;
    }

    private static StringComparison PathCase
        => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static string Trimmed(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    private static bool SamePath(string a, string b) => string.Equals(Trimmed(a), Trimmed(b), PathCase);

    private static bool IsInside(string path, string folder)
        => (Trimmed(path) + Path.DirectorySeparatorChar)
            .StartsWith(Trimmed(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, PathCase);

    private static bool HasData(string root)
        => Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any();

    private static bool CanWrite(string folder)
    {
        var probe = Path.Combine(folder, ".agopenweb-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Copied beside the target and renamed when whole, so a power cut never leaves half a data
    // folder that looks complete. The copy runs again at the next start.
    private static void CopyRoot(string from, string to)
    {
        if (HasData(to) || !Directory.Exists(from)) return;
        var part = to + ".copying";
        if (Directory.Exists(part)) Directory.Delete(part, true);
        try
        {
            CopyFolder(new DirectoryInfo(from), part);
            if (Directory.Exists(to)) Directory.Delete(to); // empty, or this throws
            Directory.Move(part, to);
        }
        catch
        {
            try { if (Directory.Exists(part)) Directory.Delete(part, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void CopyFolder(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in from.EnumerateFiles()) f.CopyTo(Path.Combine(to, f.Name));
        foreach (var d in from.EnumerateDirectories())
            if (d.LinkTarget == null) CopyFolder(d, Path.Combine(to, d.Name));
    }

    private static (string Folder, string CopyFrom, string Previous) Read()
    {
        string folder = "", copyFrom = "", previous = "";
        try
        {
            if (File.Exists(_file))
                foreach (var line in File.ReadAllLines(_file))
                {
                    if (line.StartsWith("folder=", StringComparison.Ordinal)) folder = line[7..];
                    else if (line.StartsWith("copyFrom=", StringComparison.Ordinal)) copyFrom = line[9..];
                    else if (line.StartsWith("previous=", StringComparison.Ordinal)) previous = line[9..];
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (folder, copyFrom, previous);
    }

    private static bool TryWrite(string folder, string copyFrom, string previous)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var scratch = _file + ".tmp";
            File.WriteAllLines(scratch, new[] { "folder=" + folder, "copyFrom=" + copyFrom, "previous=" + previous });
            File.Move(scratch, _file, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Publish()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("current", AppDataRoot.Documents);
            w.WriteBoolean("isDefault", Current == null && !_locked);
            w.WriteBoolean("locked", _locked);
            w.WriteString("missing", _missing ? _folder : "");
            w.WriteString("pending", _pending == null ? "" : RootIn(_pending));
            w.WriteString("error", _error);
            if (_hasBrowse)
            {
                w.WriteStartObject("browse");
                w.WriteString("path", _browsePath);
                if (_browseParent != null) w.WriteString("parent", _browseParent);
                WriteTarget(w);
                w.WriteStartArray("folders");
                foreach (var (name, path) in _folders)
                {
                    w.WriteStartObject();
                    w.WriteString("name", name);
                    w.WriteString("path", path);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        StateJson = Encoding.UTF8.GetString(ms.ToArray());
    }

    // The data folder a choice of the folder shown gives, and whether there is data in it already.
    private static void WriteTarget(Utf8JsonWriter w)
    {
        if (_browsePath.Length == 0) return;
        var target = RootIn(Normalize(_browsePath));
        w.WriteString("target", target);
        w.WriteBoolean("isCurrent", SamePath(target, AppDataRoot.Documents));
        bool has;
        try { has = HasData(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { has = false; }
        w.WriteBoolean("hasData", has);
        var settings = Path.Combine(target, "appsettings.json");
        if (has && File.Exists(settings))
            w.WriteString("dataDate", File.GetLastWriteTime(settings).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
    }
}
