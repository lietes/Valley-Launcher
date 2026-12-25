using System.IO.Compression;
using System.Text.Json;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Infrastructure.Game;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Profiles;

namespace ValleyLauncher.Tests;

internal static partial class Program
{
    private static void LauncherRegressionTests()
    {
        var data = Path.Combine(_root, "regression");
        var mods = Directory.CreateDirectory(Path.Combine(data, "Mods")).FullName;
        var scanner = new ModScanner();
        var installer = new ModInstaller(scanner);
        var launcher = new GameLauncher(data);
        foreach (var smapi in new[] { false, true })
            Check($"missing path is handled, SMAPI={smapi}", launcher.Launch(GameInstallation.Invalid("fixture"), smapi).Status == LaunchStatus.NotFound);

        Check("compare fourth version field", SemanticVersion.Parse("1.2.3.5") > SemanticVersion.Parse("1.2.3.4"));
        Check("compare numeric prerelease", SemanticVersion.Parse("1.0-beta.10") > SemanticVersion.Parse("1.0-beta.2"));

        string Archive(string id, bool defaults = false)
        {
            var path = Path.Combine(data, Guid.NewGuid().ToString("N") + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var manifest = new StreamWriter(zip.CreateEntry("example/manifest.json").Open()))
                manifest.Write(JsonSerializer.Serialize(new { Name = "Shared", UniqueID = id, Version = "1.0" }));
            if (defaults)
            {
                using var config = new StreamWriter(zip.CreateEntry("example/config.json").Open());
                config.Write("template");
            }
            return path;
        }

        InstallPlan Preview(params string[] files) =>
            installer.CreatePlan(mods, files, out var error) ?? throw new InvalidOperationException(error);

        var both = installer.Execute(Preview(Archive("A"), Archive("B")));
        Check("reserve unique targets for same name", both.Success && both.Written.Count == 2 && scanner.Scan(mods).Count == 2);
        var repeated = installer.Execute(Preview(Archive("A"), Archive("a")));
        Check("reject ambiguous updates", !repeated.Success && repeated.Skipped.Count == 2 && repeated.Written.Count == 0);
        var folder = both.Written.First(i => i.UniqueId == "A").TargetFolder;
        var configPath = Path.Combine(folder, "config.json");
        var userPath = Path.Combine(folder, "user-config.json");
        File.WriteAllText(configPath, "player");
        File.WriteAllText(userPath, "extra");
        var updated = installer.Execute(Preview(Archive("A", true)));
        Check("preserve player files", updated.Success && File.ReadAllText(configPath) == "player" && File.ReadAllText(userPath) == "extra");
        Check("retain new defaults", File.ReadAllText(Path.Combine(updated.BackupFolder!, ".defaults", Path.GetFileName(folder), "config.json")) == "template");
        var locked = Preview(Archive("A", true));
        using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Check("config locked prevents replacement", !installer.Execute(locked).Success);
        Check("config failure leaves old version", File.ReadAllText(configPath) == "player" && File.ReadAllText(userPath) == "extra");

        var occupied = Preview(Archive("C"));
        var unexpected = Directory.CreateDirectory(occupied.Items.Single().TargetFolder).FullName;
        var keep = Path.Combine(unexpected, "keep.txt");
        File.WriteAllText(keep, "untouched");
        Check("no overwrite after preview", !installer.Execute(occupied).Success && File.ReadAllText(keep) == "untouched");
        var changed = Preview(Archive("A"));
        File.WriteAllText(Path.Combine(folder, "manifest.json"), """{"Name":"Other","UniqueID":"Other","Version":"1.0"}""");
        Check("verify update identity", !installer.Execute(changed).Success && File.ReadAllText(configPath) == "player");
        var mixed = installer.Execute(Preview(Archive("D"), Archive("")));
        Check("partial result reports actual IDs", mixed.Status == InstallStatus.Partial && !mixed.Success &&
            mixed.Written.Single().UniqueId == "D" && mixed.Skipped.Count == 1);

        var sample = Directory.CreateDirectory(Path.Combine(data, "switches")).FullName;
        var framework = Directory.CreateDirectory(Path.Combine(sample, ".Framework")).FullName;
        var pack = Directory.CreateDirectory(Path.Combine(sample, "Pack")).FullName;
        File.WriteAllText(Path.Combine(framework, "manifest.json"), """{"Name":"Base","UniqueID":"Lib","Version":"1.0"}""");
        File.WriteAllText(Path.Combine(pack, "manifest.json"), """{"Name":"Pack","UniqueID":"Pack","Version":"1.0","ContentPackFor":{"UniqueID":"Lib"}}""");
        var original = scanner.Scan(sample);
        var dependency = original.Mods.Single(m => m.UniqueId == "Lib");
        var enabler = new ModEnabler();
        Check("enable test dependency", enabler.TrySetEnabled(dependency, true, out _));
        var refreshed = scanner.RefreshSwitches(original, [dependency], true);
        Check("incremental switch refreshes dependencies", refreshed.EnabledCount == 2 && refreshed.IssueCount == 0 &&
            refreshed.Mods.Single(m => m.UniqueId == "Lib").RelativePath == "Framework");
        Check("previous switch snapshot stays immutable", original.EnabledCount == 1 && original.IssueCount == 1);
        Check("disable two test mods", refreshed.Mods.All(m => enabler.TrySetEnabled(m, false, out _)));
        var batch = scanner.RefreshSwitches(refreshed, refreshed.Mods, false);
        var full = scanner.Scan(sample);
        Check("batch switch agrees with full scan", batch.EnabledCount == 0 && batch.IssueCount == full.IssueCount &&
            batch.Mods.Select(m => m.RelativePath).SequenceEqual(full.Mods.Select(m => m.RelativePath)));

        var profiles = new ProfileService(data, new ModEnabler());
        var state = profiles.Load().ForDirectory(mods);
        profiles.Save(state);
        var first = state.Active!;
        var draft = state.Draft();
        draft.Active!.Enabled.Add("D");
        Check("draft does not overwrite original", first.Enabled.Count == 0);
        using (File.Open(profiles.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            profiles.Save(draft);
            Check("report write failure", profiles.LastError != null);
        }
        var restored = profiles.Load();
        Check("persist intentional empty profile", !restored.IsNew && restored.Active!.Enabled.Count == 0);
        var other = restored.ForDirectory(Path.Combine(data, "other"));
        Check("new directory has its own default", other.Active != null && other.Active.Id != first.Id);
        other.Active!.Name = "Other";
        profiles.Save(other);
        Check("profile isolation across directories", profiles.Load().ForDirectory(mods).Active!.Id == first.Id);
    }
}
