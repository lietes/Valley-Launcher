using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Mods;

namespace ValleyLauncher.App.Tests;

// Runs against temporary Mods trees and in-memory Nexus services. No launcher window or user data.
internal static partial class Program
{
    private static int _passed;

    [STAThread]
    private static int Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var temp = Directory.CreateTempSubdirectory("vl-app-regression-");
        try
        {
            DeleteTests(Path.Combine(temp.FullName, "delete"));
            RenameTests(Path.Combine(temp.FullName, "rename"));
            SourceTests(Path.Combine(temp.FullName, "sources"));
            RequirementTests();
            ExperienceTests(Path.Combine(temp.FullName, "experience"));
            Console.WriteLine($"Passed {_passed} checks.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally { temp.Delete(recursive: true); }
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException($"FAIL  {name}");
        _passed++;
        Console.WriteLine($"PASS  {name}");
    }

    private static void Until(Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        while (!done())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Dispatcher timeout");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(2);
        }
    }

    private static ModsPageViewModel Page(string root)
    {
        var scanner = new ModScanner();
        return new ModsPageViewModel(new AppSettings { ModsPath = root, ModFolderView = true },
            scanner, new ModEnabler(), new ModInstaller(scanner));
    }

    private static string WriteMod(string dir, string id, params string[] keys)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"),
            JsonSerializer.Serialize(new { Name = id, UniqueID = id, Version = "1.0", UpdateKeys = keys }));
        return dir;
    }

    private static ModFolderRow Folder(ModsPageViewModel page, string name) =>
        page.DisplayRows.OfType<ModFolderRow>().Single(f => f.Name == name);

    private static void DeleteTests(string root)
    {
        var group = Path.Combine(root, "Group");
        WriteMod(Path.Combine(group, "A"), "First");
        var page = Page(root);
        var removed = new List<string>();
        page.ModsDeleted += ids => removed.AddRange(ids);
        page.Scan();
        page.Query = "First";
        var second = WriteMod(Path.Combine(group, "B"), "Second");
        var row = Folder(page, "Group");
        page.DeleteFolderCommand.Execute(row);
        Check(Directory.Exists(group), "no deletion without a confirmation handler");
        page.ConfirmDeleteFolder = (_, _, mods) =>
        {
            Check(mods.Select(m => m.UniqueId).Order().SequenceEqual(["First", "Second"]),
                "preview includes unsynced and filtered-out mods");
            return false;
        };
        page.DeleteFolderCommand.Execute(row);
        Check(Directory.Exists(second) && removed.Count == 0, "cancel preserves files and profile");
        page.ConfirmDeleteFolder = (_, _, _) =>
        {
            WriteMod(Path.Combine(group, "C"), "Third");
            return true;
        };
        page.DeleteFolderCommand.Execute(row);
        Check(page.ActionFailed && page.Snapshot().Count == 3 && removed.Count == 0,
            "addition during confirmation aborts before any write and refreshes list");
        page.ConfirmDeleteFolder = (_, _, _) =>
        {
            WriteMod(second, "Change");
            return true;
        };
        page.DeleteFolderCommand.Execute(Folder(page, "Group"));
        Check(page.ActionFailed && page.Snapshot().Mods.Any(m => m.UniqueId == "Change") && removed.Count == 0,
            "changed manifest aborts deletion");
        page.Query = "";
        page.ConfirmDeleteFolder = (_, _, _) => true;
        var locked = Path.Combine(second, "busy.dat");
        using (File.Open(locked, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            page.DeleteFolderCommand.Execute(Folder(page, "Group"));
        Check(page.ActionFailed && removed.SequenceEqual(["First"]) && page.Snapshot().Count == 2 &&
            File.Exists(Path.Combine(second, "manifest.json")), "mid-delete failure refreshes only actually removed IDs");
        WriteMod(Path.Combine(root, "Other"), "Third");
        page.DeleteFolderCommand.Execute(Folder(page, "Group"));
        Check(!Directory.Exists(group) && page.Snapshot().Count == 1 && removed.SequenceEqual(["First", "Change"]),
            "retry preserves the profile ID of a surviving duplicate");

        var empty = Directory.CreateDirectory(Path.Combine(root, "Empty")).FullName;
        page.Scan();
        page.ConfirmDeleteFolder = (_, _, _) => { File.WriteAllText(Path.Combine(empty, "new.txt"), "keep"); return true; };
        page.DeleteFolderCommand.Execute(Folder(page, "Empty"));
        Check(File.Exists(Path.Combine(empty, "new.txt")) && !Folder(page, "Empty").IsEmpty,
            "new non-mod files are preserved");
        var stale = Folder(page, "Empty");
        WriteMod(empty, "NowAMod");
        page.ConfirmDeleteFolder = (_, _, _) => throw new Exception("stale folder prompt");
        page.DeleteFolderCommand.Execute(stale);
        Check(Directory.Exists(empty) && page.Snapshot().Mods.Any(m => m.UniqueId == "NowAMod"),
            "a folder replaced by a mod must be reselected");
        var blank = Directory.CreateDirectory(Path.Combine(root, "Blank")).FullName;
        page.Scan();
        page.ConfirmDeleteFolder = (_, _, mods) => mods.Count == 0;
        page.DeleteFolderCommand.Execute(Folder(page, "Blank"));
        Check(!Directory.Exists(blank), "confirmed empty folder deletion");
    }

    private static void RenameTests(string root)
    {
        WriteMod(Path.Combine(root, ".Art", "A"), "DisabledByParent");
        WriteMod(Path.Combine(root, "Live", "B"), "Enabled");
        Directory.CreateDirectory(Path.Combine(root, ".Taken"));
        var page = Page(root);
        page.Scan();
        var row = Folder(page, ".Art");
        page.ToggleFolderCommand.Execute(row);
        page.PromptRenameFolder = (name, validate) =>
        {
            Check(name == "Art" && validate("Live") != null && validate("Taken") != null &&
                validate(".name") != null && validate("CON") != null && validate("New") == null,
                "edit excludes hidden prefix and checks both active/disabled collisions");
            return "New";
        };
        page.RenameFolderCommand.Execute(row);
        Check(Folder(page, ".New").IsExpanded && !Directory.Exists(Path.Combine(root, "New")) &&
            page.Snapshot().Mods.Single(m => m.UniqueId == "DisabledByParent").IsDisabled,
            "rename preserves disabled prefix, nested state and expansion");
        page.PromptRenameFolder = (_, _) => "new";
        page.RenameFolderCommand.Execute(Folder(page, ".New"));
        Check(Folder(page, ".new").IsExpanded && page.Snapshot().DisabledCount == 1,
            "case-only rename preserves disabled state");
        page.PromptRenameFolder = (_, _) => "Active";
        page.RenameFolderCommand.Execute(Folder(page, "Live"));
        Check(Directory.Exists(Path.Combine(root, "Active")) && page.Snapshot().EnabledCount == 1,
            "normal rename preserves enabled state");
    }

    private static void SourceTests(string root)
    {
        var records = new List<ModSourceRecord>();
        for (var i = 1; i <= 100; i++)
        {
            var dir = WriteMod(Path.Combine(root, $"M{i}"), $"Mod{i}");
            records.Add(new ModSourceRecord($"MOD{i}", NexusConstants.GameDomain, i, 1, "mod.zip", "1.0", dir, DateTimeOffset.UtcNow));
        }
        WriteMod(Path.Combine(root, "M99"), "Mod99", "Nexus:999@alt");
        WriteMod(Path.Combine(root, "M100"), "Mod100", "Nexus:bad");
        records.Add(records[0] with { ModId = 501, InstalledAt = DateTimeOffset.UtcNow.AddDays(-1) });
        records.Add(records[0] with { GameDomain = "other", ModId = 502 });
        var page = Page(root);
        var reads = 0;
        page.LoadModSources = () => { reads++; return records; };
        long[] queried = [];
        page.FetchLatestModVersionsBatch = (ids, _) =>
        {
            queried = ids.ToArray();
            return Task.FromResult<IReadOnlyDictionary<long, string>>(ids.ToDictionary(id => id, _ => "2.0"));
        };
        page.Scan();
        Until(() => page.Rows.Count(r => r.HasUpdate) == 99);
        Check(reads == 1 && queried.Order().SequenceEqual(Enumerable.Range(1, 98).Select(i => (long)i).Append(999)),
            "100 mods use one source read, valid keys win, invalid Nexus keys do not fall back");
        page.Query = "Mod1";
        page.FilterIndex = 2;
        page.FilterIndex = 0;
        page.Query = "";
        var first = page.Rows.Single(r => r.Mod.UniqueId == "Mod1");
        page.ShowModInfoCommand.Execute(first);
        Check(page.ActiveModInfo?.NexusModId == 1 && reads == 1, "search, filter, update results and details reuse source index");
        page.CloseModInfo();
        page.ShowModInfoCommand.Execute(page.Rows.Single(r => r.Mod.UniqueId == "Mod100"));
        Check(page.ActiveModInfo is { HasNexusModId: false } && reads == 1, "modal also respects invalid explicit key");
        page.CloseModInfo();
        var detail = new ModDetailViewModel(new NexusModDetail(1, "Test", "Author", "", "1.0", "", null, null,
                0, 0, "", [], null, null, false, true, 0,
                new NexusRequirements([new NexusRequirement(2, "Library", null, null, false)], [], true), []),
            new TestConnection(), new TestQueue(), _ => { }, () => { }, () => { }, () => { }, _ => Task.FromResult<string?>(null));
        page.ScanCompleted += () => detail.RefreshInstallation(page.Snapshot(), page.SourceIndex);
        first.IsEnabled = false;
        Check(reads == 1 && page.Snapshot().DisabledCount == 1, "switch reuses source index");
        Check(detail.HasLocalInstallation && detail.RequirementRows.Single().IsInstalled,
            "discovery and prerequisite refresh share the same source snapshot");
        records.Clear();
        page.Scan();
        Check(!detail.HasLocalInstallation && !detail.RequirementRows.Single().IsInstalled,
            "discovery drops removed sources on rescan");
        Check(reads == 2 && page.Rows.Count(r => r.HasUpdate) == 1 && page.SourceIndex.Find("Mod1") == null,
            "full scan reloads source once and clears stale badges");
    }
}
