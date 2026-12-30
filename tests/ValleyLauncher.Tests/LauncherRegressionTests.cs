using System.IO.Compression;
using System.Text.Json;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Theming;
using ValleyLauncher.Infrastructure.Game;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Profiles;
using ValleyLauncher.Infrastructure.Storage;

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
        Directory.CreateDirectory(Path.Combine(sample, "Empty"));
        var notes = Directory.CreateDirectory(Path.Combine(sample, "Notes")).FullName;
        File.WriteAllText(Path.Combine(notes, "readme.txt"), "not empty");
        Directory.CreateDirectory(Path.Combine(sample, "__MACOSX", "junk"));
        Directory.CreateDirectory(Path.Combine(pack, "assets"));
        var original = scanner.Scan(sample);
        Check("folder snapshot distinguishes empty from files and stops at manifests",
            original.Folders.Count == 2 && original.Folders.Contains(new ScannedFolder("Empty", true)) &&
            original.Folders.Contains(new ScannedFolder("Notes", false)));
        var dependency = original.Mods.Single(m => m.UniqueId == "Lib");
        var enabler = new ModEnabler();
        Check("enable test dependency", enabler.TrySetEnabled(dependency, true, out _));
        var refreshed = scanner.RefreshSwitches(original, [dependency], true);
        Check("switch preserves empty and non-mod directories", refreshed.Folders.SequenceEqual(original.Folders));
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

        // L2: ProfileService.Apply 容忍缺失模组 ID 且保留记录，但仍拦截同名重复 UniqueID。
        var tolerantDir = Directory.CreateDirectory(Path.Combine(data, "tolerant-profile")).FullName;
        var presentA = Directory.CreateDirectory(Path.Combine(tolerantDir, ".ModA")).FullName;
        var presentB = Directory.CreateDirectory(Path.Combine(tolerantDir, "ModB")).FullName;
        File.WriteAllText(Path.Combine(presentA, "manifest.json"), """{"Name":"ModA","UniqueID":"Author.ModA","Version":"1.0"}""");
        File.WriteAllText(Path.Combine(presentB, "manifest.json"), """{"Name":"ModB","UniqueID":"Author.ModB","Version":"1.0"}""");
        var tolerantProfile = new ModProfile
        {
            Name = "Tolerant",
            Enabled = new HashSet<string>(["Author.ModA", "Author.DeletedMod"], StringComparer.OrdinalIgnoreCase)
        };
        var applyErrors = new List<string>();
        var applyChanges = profiles.Apply(tolerantProfile, scanner.Scan(tolerantDir), applyErrors);
        var postApplyScan = scanner.Scan(tolerantDir);
        Check("profile apply tolerates missing ids and toggles installed mods",
            applyErrors.Count == 0 && applyChanges == 2
            && !postApplyScan.Mods.Single(m => m.UniqueId == "Author.ModA").IsDisabled
            && postApplyScan.Mods.Single(m => m.UniqueId == "Author.ModB").IsDisabled);
        Check("profile apply preserves missing ids in profile",
            tolerantProfile.Enabled.Contains("Author.DeletedMod") && tolerantProfile.Enabled.Contains("Author.ModA"));

        var dupDir = Directory.CreateDirectory(Path.Combine(data, "dup-profile")).FullName;
        var dup1 = Directory.CreateDirectory(Path.Combine(dupDir, ".Dup1")).FullName;
        var dup2 = Directory.CreateDirectory(Path.Combine(dupDir, ".Dup2")).FullName;
        File.WriteAllText(Path.Combine(dup1, "manifest.json"), """{"Name":"Dup","UniqueID":"Author.Dup","Version":"1.0"}""");
        File.WriteAllText(Path.Combine(dup2, "manifest.json"), """{"Name":"Dup","UniqueID":"Author.Dup","Version":"1.0"}""");
        var dupErrors = new List<string>();
        var dupChanges = profiles.Apply(new ModProfile { Enabled = new HashSet<string>(["Author.Dup"], StringComparer.OrdinalIgnoreCase) },
            scanner.Scan(dupDir), dupErrors);
        Check("profile apply still rejects duplicate unique ids", dupChanges == 0 && dupErrors.Count == 1);

        // L1: Mods 根目录游离 manifest.json 不得吞噬子模组，且 ModEnabler 拒绝启停根目录。
        var strayRoot = Directory.CreateDirectory(Path.Combine(data, "stray-root", "Mods")).FullName;
        File.WriteAllText(Path.Combine(strayRoot, "manifest.json"), """{"Name":"Stray","UniqueID":"Bad.Stray","Version":"1.0"}""");
        var realA = Directory.CreateDirectory(Path.Combine(strayRoot, "RealModA")).FullName;
        var realB = Directory.CreateDirectory(Path.Combine(strayRoot, "RealModB")).FullName;
        File.WriteAllText(Path.Combine(realA, "manifest.json"), """{"Name":"RealA","UniqueID":"Good.A","Version":"1.0"}""");
        File.WriteAllText(Path.Combine(realB, "manifest.json"), """{"Name":"RealB","UniqueID":"Good.B","Version":"1.0"}""");
        var strayScan = scanner.Scan(strayRoot);
        Check("scanner ignores stray manifest in Mods root",
            strayScan.Count == 2 && strayScan.Mods.All(m => m.RelativePath != "." && m.UniqueId != "Bad.Stray"));
        var fakeRootMod = new ScannedMod
        {
            FolderPath = strayRoot,
            RelativePath = ".",
            IsDisabled = false,
            Manifest = ModManifest.TryParse("""{"Name":"Stray","UniqueID":"Bad.Stray","Version":"1.0"}""", out var strayManifest, out _) ? strayManifest : null
        };
        Check("enabler refuses root relative path",
            !enabler.TrySetEnabled(fakeRootMod, false, out var rootErr)
            && !string.IsNullOrWhiteSpace(rootErr)
            && Directory.Exists(strayRoot)
            && !Directory.Exists(Path.Combine(Path.GetDirectoryName(strayRoot)!, ".Mods")));

        // ModDeleter: 拒绝根目录/越界目录/UniqueID 不匹配，正常永久删除（含只读文件）。
        var deleter = new ModDeleter();
        Check("deleter refuses root path", !deleter.TryDelete(fakeRootMod, strayRoot, out _) && Directory.Exists(strayRoot));
        var outsideDir = Directory.CreateDirectory(Path.Combine(data, "outside-mod")).FullName;
        File.WriteAllText(Path.Combine(outsideDir, "manifest.json"), """{"Name":"Out","UniqueID":"Out.Mod","Version":"1.0"}""");
        var outsideMod = new ScannedMod { FolderPath = outsideDir, RelativePath = "..\\outside-mod", IsDisabled = false };
        Check("deleter refuses traversal outside mods root", !deleter.TryDelete(outsideMod, strayRoot, out _) && Directory.Exists(outsideDir));
        var realModA = strayScan.Mods.Single(m => m.UniqueId == "Good.A");
        var roFile = Path.Combine(realModA.FolderPath, "readonly.txt");
        File.WriteAllText(roFile, "lock");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);
        Check("deleter permanently removes mod with readonly file",
            deleter.TryDelete(realModA, strayRoot, out var delErr) && delErr is null && !Directory.Exists(realModA.FolderPath));
        Check("deleter leaves sibling mods intact", Directory.Exists(realB));

        // SettingsStore 旧版枚举兼容迁移：Window -> Journal, Field/Pine/Sage/Spring -> Autumn, Plain -> Mono，且不丢失其他设置字段。
        var settingsDir = Directory.CreateDirectory(Path.Combine(data, "settings-compat")).FullName;
        var store = new SettingsStore(settingsDir);
        File.WriteAllText(store.FilePath, """
        {
          "gamePath": "D:\\Games\\Stardew",
          "layout": "Window",
          "palette": "Field",
          "theme": "Dark",
          "background": "Solid",
          "nxmPreviousHandlerCommand": "\"C:\\Old\\vortex.exe\" \"%1\""
        }
        """);
        var migratedField = store.Load();
        Check("settings migrates Window+Field losslessly",
            migratedField.Layout == LayoutKind.Journal
            && migratedField.Palette == PaletteKind.Autumn
            && migratedField.Theme == AppearanceMode.Dark
            && migratedField.Background == BackgroundMode.Solid
            && migratedField.GamePath == @"D:\Games\Stardew"
            && migratedField.NxmPreviousHandlerCommand == "\"C:\\Old\\vortex.exe\" \"%1\"");

        File.WriteAllText(store.FilePath, """{"layout":"Page","palette":"Plain","gamePath":"D:\\Keep"}""");
        var migratedPlain = store.Load();
        Check("settings migrates Page+Plain to Page+Mono",
            migratedPlain.Layout == LayoutKind.Page
            && migratedPlain.Palette == PaletteKind.Mono
            && migratedPlain.GamePath == @"D:\Keep");

        foreach (var legacyPalette in new[] { "Pine", "Sage", "Spring", "Summer", "Winter", "UnknownFuture" })
        {
            File.WriteAllText(store.FilePath, $$"""{"layout":"Journal","palette":"{{legacyPalette}}"}""");
            var loaded = store.Load();
            Check($"settings maps legacy/pending palette {legacyPalette} to Autumn",
                loaded.Layout == LayoutKind.Journal && loaded.Palette == PaletteKind.Autumn);
        }

        var fresh = new SettingsStore(Path.Combine(store.DataDirectory, "fresh-" + Guid.NewGuid().ToString("N")));
        var defaults = fresh.Load();
        Check("first run uses circle and solid background with debug off",
            fresh.ReadError is null && defaults.StartupIntro == IntroStyle.Circle &&
            defaults.Background == BackgroundMode.Solid && !defaults.DebugMode);
        defaults.StartupIntro = IntroStyle.Pixel;
        defaults.Background = BackgroundMode.Image;
        fresh.Save(defaults);
        var saved = new SettingsStore(fresh.DataDirectory).Load();
        Check("explicit pixel and image settings survive restart",
            fresh.LastError is null && saved.StartupIntro == IntroStyle.Pixel && saved.Background == BackgroundMode.Image);

        foreach (var style in Enum.GetValues<IntroStyle>())
        {
            var chosen = new AppSettings { StartupIntro=style, Theme=AppearanceMode.Dark, Layout=LayoutKind.Page };
            store.Save(chosen);
            var actual=store.Load();
            Check($"startup intro {style} round trips independently",
                store.ReadError is null && actual.StartupIntro==style && actual.Theme==AppearanceMode.Dark &&
                actual.Layout==LayoutKind.Page && !File.ReadAllText(store.FilePath).Contains("showStartupIntro"));
        }
        foreach (var (json,expected) in new (string,IntroStyle)[]
        {
            ("""{}""",IntroStyle.Circle),
            ("""{"showStartupIntro":false}""",IntroStyle.Off),
            ("""{"showStartupIntro":true}""",IntroStyle.Circle),
            ("""{"showStartupIntro":false,"startupIntro":"Circle"}""",IntroStyle.Circle),
            ("""{"startupIntro":"Paper","showStartupIntro":false}""",IntroStyle.Paper),
            ("""{"startupIntro":"Unknown"}""",IntroStyle.Circle)
        })
        {
            File.WriteAllText(store.FilePath,json);
            var actual=store.Load();
            Check($"startup intro compatibility {json}", store.ReadError is null &&
                actual.StartupIntro == expected && actual.Background == BackgroundMode.Solid);
        }

        Check("debug shortcuts default off for new and existing settings",
            !new AppSettings().DebugMode && !store.Load().DebugMode);
        var debug = new AppSettings { StartupIntro = IntroStyle.Off, DebugMode = true, NxmProtocolEnabled = false };
        store.Save(debug);
        var reopened = new SettingsStore(store.DataDirectory);
        var enabled = reopened.Load();
        Check("debug shortcuts persist independently of startup and protocol settings",
            reopened.ReadError is null && enabled.DebugMode && enabled.StartupIntro == IntroStyle.Off && !enabled.NxmProtocolEnabled);
        enabled.DebugMode = false;
        reopened.Save(enabled);
        Check("debug shortcuts can be disabled again", reopened.LastError is null && !store.Load().DebugMode);
    }
}
