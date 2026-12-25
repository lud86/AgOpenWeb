// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace AgOpenWeb.Services.Tests;

/// <summary>The data folder chosen in App Settings (lud86 fork): copied at the next start, never merged,
/// and the old folder left as it is.</summary>
[TestFixture]
[NonParallelizable] // the choice is process-wide
public class DataFolderChoiceTests
{
    private string _tmp = null!, _file = null!, _a = null!, _b = null!;
    private string? _oldData;

    [SetUp]
    public void SetUp()
    {
        _oldData = Environment.GetEnvironmentVariable(AppDataRoot.EnvVar);
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, null);
        _tmp = Path.Combine(Path.GetTempPath(), "aow-folder-" + Guid.NewGuid().ToString("N"));
        _a = Directory.CreateDirectory(Path.Combine(_tmp, "a")).FullName;
        _b = Directory.CreateDirectory(Path.Combine(_tmp, "b")).FullName;
        _file = Path.Combine(_tmp, "choice.txt");
        // Start in folder a, with a field in it, so the user's own Documents is never touched.
        File.WriteAllLines(_file, new[] { "folder=" + _a, "copyFrom=", "previous=" });
        Put(_a, "ma parcelle é");
        DataFolderChoice.ApplyAtStart(_file);
    }

    [TearDown]
    public void TearDown()
    {
        File.Delete(_file);
        DataFolderChoice.ApplyAtStart(_file); // back to the default
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _oldData);
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static void Put(string folder, string text)
    {
        Directory.CreateDirectory(Path.Combine(folder, "AgOpenWeb", "Fields", "F1"));
        File.WriteAllText(FieldIn(folder), text);
    }

    private static string FieldIn(string folder) => Path.Combine(folder, "AgOpenWeb", "Fields", "F1", "field.geojson");
    private static string Root(string folder) => Path.Combine(folder, "AgOpenWeb");
    private static JsonElement State() => JsonDocument.Parse(DataFolderChoice.StateJson).RootElement;

    [Test]
    public void A_choice_is_copied_at_the_next_start_and_the_old_folder_stays()
    {
        DataFolderChoice.Choose(_b);
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_a)), "nothing moves while running");
        Assert.That(State().GetProperty("pending").GetString(), Is.EqualTo(Root(_b)));

        Put(_a, "changed before closing");
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_b)));
        Assert.That(File.ReadAllText(FieldIn(_b)), Is.EqualTo("changed before closing"));
        Assert.That(File.Exists(FieldIn(_a)), Is.True);

        Put(_b, "new work");
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(File.ReadAllText(FieldIn(_b)), Is.EqualTo("new work"), "copied once only");
    }

    [Test]
    public void The_fields_folder_in_the_copied_settings_follows()
    {
        var s = new SettingsService();
        s.Load();
        s.Save();
        DataFolderChoice.Choose(_b);
        DataFolderChoice.ApplyAtStart(_file);
        var moved = new SettingsService();
        moved.Load();
        Assert.That(moved.Settings.FieldsDirectory, Is.EqualTo(Path.Combine(Root(_b), "Fields")));
    }

    [Test]
    public void Data_already_there_is_used_as_it_is()
    {
        Put(_b, "already there");
        DataFolderChoice.Choose(Root(_b)); // the AgOpenWeb folder itself: its parent is meant
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_b)));
        Assert.That(File.ReadAllText(FieldIn(_b)), Is.EqualTo("already there"));
    }

    [Test]
    public void A_copy_that_fails_keeps_the_old_folder()
    {
        DataFolderChoice.Choose(_b);
        Directory.Delete(_b, true);
        File.WriteAllText(_b, "a file where the folder was");
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(DataFolderChoice.StartProblem, Is.EqualTo("copy"));
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_a)));
    }

    [Test]
    public void A_folder_not_there_falls_back_and_comes_back()
    {
        Directory.Move(_a, _a + "-unplugged");
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(DataFolderChoice.StartProblem, Is.EqualTo("missing"));
        Assert.That(AppDataRoot.Documents, Is.Not.EqualTo(Root(_a)));
        Directory.Move(_a + "-unplugged", _a);
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_a)));
    }

    [Test]
    public void Bad_choices_are_refused()
    {
        DataFolderChoice.Choose(Path.Combine(Root(_a), "Fields"));
        Assert.That(State().GetProperty("error").GetString(), Is.EqualTo("inside"));
        DataFolderChoice.Choose(Path.Combine(_tmp, "nowhere"));
        Assert.That(State().GetProperty("error").GetString(), Is.EqualTo("notfound"));
        DataFolderChoice.Choose(AppContext.BaseDirectory);
        Assert.That(State().GetProperty("error").GetString(), Is.EqualTo("program"));
        Assert.That(State().GetProperty("pending").GetString(), Is.Empty);
    }

    [Test]
    public void Choosing_the_folder_in_use_takes_a_change_back()
    {
        DataFolderChoice.Choose(_b);
        DataFolderChoice.Choose(_a);
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_a)));
        Assert.That(Directory.Exists(Root(_b)), Is.False);
    }

    [Test]
    public void The_environment_variable_goes_before_the_choice()
    {
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _b);
        DataFolderChoice.ApplyAtStart(_file);
        Assert.That(AppDataRoot.Documents, Is.EqualTo(Root(_b)));
        Assert.That(State().GetProperty("locked").GetBoolean(), Is.True);
    }

    [Test]
    public void Browse_lists_the_folders()
    {
        DataFolderChoice.Browse("");
        Assert.That(State().GetProperty("browse").GetProperty("folders").GetArrayLength(), Is.GreaterThan(0));
        DataFolderChoice.Browse(_tmp);
        var b = State().GetProperty("browse");
        Assert.That(b.GetProperty("folders").EnumerateArray().Select(f => f.GetProperty("name").GetString()), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(b.GetProperty("target").GetString(), Is.EqualTo(Root(_tmp)));
    }
}
