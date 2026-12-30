using System.IO.Compression;
using System.Text.Json;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Downloads;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.Tests;

internal static partial class Program
{
    private static async Task ReviewTests()
    {
        var data = Directory.CreateDirectory(Path.Combine(_root, "review")).FullName;
        var mods = Directory.CreateDirectory(Path.Combine(data, "Mods")).FullName;
        var root = Directory.CreateDirectory(Path.Combine(mods, "Lite")).FullName;
        var scanner = new ModScanner();
        var installer = new ModInstaller(scanner);
        const string id = "Test.Lite";
        string Manifest(string version, string? entry = "bin/lib.dll", string? minimum = null) =>
            JsonSerializer.Serialize(new { Name = "Lite", UniqueID = id, Version = version,
                EntryDll = entry, MinimumApiVersion = minimum });
        void WriteInstalled(string version) =>
            File.WriteAllText(Path.Combine(root, "manifest.json"), Manifest(version, minimum: "4.4"));
        InstallPlan Preview(string version, string entry = "bin/lib.dll", string? api = null)
        {
            var path = Path.Combine(data, Guid.NewGuid().ToString("N") + ".zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("lite/manifest.json").Open());
                writer.Write(Manifest(version, entry, api));
                writer.Close();
                zip.CreateEntry("lite/bin/lib.dll");
            }
            return installer.CreatePlan(mods, [path], out var reason, "4.3") ?? throw new InvalidOperationException(reason);
        }

        WriteInstalled("2.0");
        var config = Path.Combine(root, "config.json");
        File.WriteAllText(config, "player");
        var initial = scanner.Scan(mods, smapiVersion: "4.3");
        var issues = initial.Mods.Single().Issues;
        Check("scan API too old and entry missing", issues.Any(i => i.Kind == ModIssueKind.SmapiTooOld)
            && issues.Any(i => i.Kind == ModIssueKind.InvalidEntryDll));
        foreach (var version in new[] { null, "unknown", "4.4", "v4.5" })
            Check($"scan no false API issue ({version})", !scanner.Scan(mods, smapiVersion: version).Mods.Single()
                .Issues.Any(i => i.Kind == ModIssueKind.SmapiTooOld));
        var disabled = Path.Combine(mods, ".Lite");
        Directory.Move(root, disabled);
        var refreshed = scanner.RefreshSwitches(initial, initial.Mods, false);
        Check("switch retains API context", refreshed.Mods.Single().IsDisabled &&
            refreshed.Mods.Single().Issues.Any(i => i.Kind == ModIssueKind.SmapiTooOld));
        Directory.Move(disabled, root);
        var pack = Directory.CreateDirectory(Path.Combine(mods, "pack")).FullName;
        File.WriteAllText(Path.Combine(pack, "manifest.json"),
            """{"Name":"Pack","UniqueID":"Test.Pack","Version":"1.0","ContentPackFor":{"UniqueID":"Test.Lite"}}""");
        Check("content pack without DLL", !scanner.Scan(mods).Mods.Single(m => m.IsContentPack).HasIssue);

        foreach (var (version, hint) in new[] { ("1.9", "降级"), ("2.0.0", "相同"), ("nightly", "识别") })
        {
            var preview = Preview(version);
            Check($"manual confirmation for {version}", preview.UpdateCount == 1 &&
                preview.AutoInstallBlockReason()?.Contains(hint) == true);
            installer.Discard(preview);
        }
        WriteInstalled("custom");
        var unknown = Preview("3.0");
        Check("manual when current version unknown", unknown.AutoInstallBlockReason() is not null);
        installer.Discard(unknown);
        WriteInstalled("2.0");
        var oldApi = Preview("3.0", api: "4.4");
        Check("preview also checks minimum API", oldApi.AutoInstallBlockReason()?.Contains("SMAPI") == true);
        installer.Discard(oldApi);
        foreach (var entry in new[] { "missing.dll", "../outside.dll", @"..\sibling\file.dll", config, "bin/../config.json" })
        {
            var broken = Preview("3.0", entry);
            Check($"invalid entry blocked {entry}", broken.SkipCount == 1 && broken.AutoInstallBlockReason() is not null &&
                installer.Execute(broken).Written.Count == 0 && File.ReadAllText(config) == "player");
        }
        var changed = Preview("3.0");
        File.Delete(Path.Combine(changed.Items.Single().SourceFolder, "bin", "lib.dll"));
        Check("entry rechecked before replacement", !installer.Execute(changed).Success && File.ReadAllText(config) == "player");
        var good = Preview("3.0");
        Check("reject wrong recovery ID", good.AutoInstallBlockReason("Test.Other") is not null);
        Check("recovery ignores case but excludes skipped items", good.CanInstallMod("test.LITE") &&
            !(good with { Items = [good.Items.Single() with { Action = InstallAction.Skip }] }).CanInstallMod(id));
        Check("upgrade can repair broken previous DLL", good.AutoInstallBlockReason("test.LITE") is null &&
            installer.Execute(good).Success && File.ReadAllText(config) == "player" &&
            !scanner.Scan(mods).Mods.Single(m => m.UniqueId == id).HasIssue);

        var settings = new SettingsStore(data);
        var first = settings.Load();
        settings.Save(first);
        var original = File.ReadAllText(settings.FilePath);
        first.NxmAutoInstall = false;
        settings.Save(first);
        Check("settings backup", File.ReadAllText(settings.FilePath + ".bak") == original);
        File.WriteAllText(settings.FilePath, "null");
        settings.Save(first);
        Check("settings external change protected", settings.LastError is not null && File.ReadAllText(settings.FilePath) == "null");
        var fallback = settings.Load();
        settings.Save(fallback);
        Check("settings fallback is read-only and safe", settings.ReadError is not null && !fallback.NxmAutoInstall &&
            !fallback.NxmProtocolEnabled && File.ReadAllText(settings.FilePath) == "null");
        File.WriteAllText(settings.FilePath, original);
        settings.Save(fallback);
        Check("temporary defaults cannot overwrite restored settings", File.ReadAllText(settings.FilePath) == original);
        var restored = settings.Load();
        settings.Save(restored);
        Check("settings reload clears guard", restored.NxmAutoInstall && settings.LastError is null);
        using (File.Open(settings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            settings.Load();
        settings.Save(fallback);
        Check("transient settings read failure protected", settings.ReadError is not null &&
            File.ReadAllText(settings.FilePath) == original);

        var sources = new ModSourceStore(Path.Combine(data, "sources.json"));
        var source = new ModSourceRecord("Test.A", "stardewvalley", 1, 1, "A.zip", "1.0", "A", DateTimeOffset.UtcNow);
        sources.Record([source]);
        var oldSources = File.ReadAllText(sources.FilePath);
        File.WriteAllText(sources.FilePath, "{");
        sources.Record([source with { UniqueId = "Test.B" }]);
        Check("bad sources protected, session remembers new record", sources.LastError is not null &&
            sources.Find("Test.B") is not null && File.ReadAllText(sources.FilePath) == "{");
        File.WriteAllText(sources.FilePath, oldSources);
        Check("recover and merge by ID", sources.Load().Count == 2 && sources.LastError is null &&
            new ModSourceStore(sources.FilePath).Load().Count == 2 && File.ReadAllText(sources.FilePath + ".bak") == oldSources);
        File.WriteAllText(sources.FilePath, """{"version":99,"records":[]}""");
        sources.Record([source]);
        Check("future sources protected", sources.LastError is not null && File.ReadAllText(sources.FilePath).Contains("99"));
        SourceConflictTests(data, source);
        await UnlabelledDownloadTests(data, mods, installer);

        var store = new QueueStore(Path.Combine(data, "queue.json"));
        var job = NewJob(DownloadState.Downloaded) with { ProfileId = "A", ExpectedUniqueId = id };
        Check("persist download profile and recovery ID", store.Save([job]) &&
            store.Load().Single() is { ProfileId: "A", ExpectedUniqueId: id });
        var prior = File.ReadAllText(store.FilePath);
        foreach (var invalid in new[] { "", "null", "{", """{"version":100,"jobs":[]}""", """{"version":1,"jobs":[null]}""" })
        {
            File.WriteAllText(store.FilePath, invalid);
            Check("invalid queue protected " + invalid, store.Load().Count == 0 && !store.Save([]) &&
                store.LastError is not null && File.ReadAllText(store.FilePath) == invalid);
        }
        var newer = NewJob(DownloadState.Done);
        File.WriteAllText(store.FilePath, prior);
        Check("queue recovery merges across subsequent saves", store.Save([newer]) && store.Save([newer]) &&
            store.Load().Count == 2 && File.ReadAllText(store.FilePath + ".bak").Contains(job.Id.ToString()));
        File.WriteAllText(store.FilePath, "[]");
        using var http = new HttpClient();
        using var queue = new DownloadQueue(new ThrowingResolver(), store, http, data);
        await queue.InitializeAsync();
        Check("queue read failure reaches UI contract", queue.PersistenceError is not null);
    }

    private static void SourceConflictTests(string data, ModSourceRecord source)
    {
        var path = Path.Combine(data, "source-conflict.json");
        var store = new ModSourceStore(path);
        var diskA = source with { FileId = 21, InstalledAt = source.InstalledAt.AddMinutes(1) };
        var b = source with { UniqueId = "Test.B", FileId = 22 };
        var c = source with { UniqueId = "Test.C", FileId = 23 };
        store.Record([diskA]);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Record([source with { UniqueId = "test.a" }, b]);
            Check("source read failure keeps pending rows", store.LastError is not null && store.Find(b.UniqueId) == b);
        }

        // 文件可读但不能替换。过时的 A 不能覆盖磁盘，B 的重试机会也不能丢失。
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var merged = store.Load();
            Check("conflict resolved while write remains locked", store.LastError is not null &&
                merged.Count == 2 && merged.Contains(diskA) && merged.Contains(b) &&
                new ModSourceStore(path).Load().Single() == diskA);
        }
        store.Record([c]);
        var persisted = new ModSourceStore(path).Load();
        Check("stale A does not block unrelated B and C", store.LastError is null && persisted.Count == 3 &&
            persisted.Contains(diskA) && persisted.Contains(b) && persisted.Contains(c));
        var newerA = source with { FileId = 24, InstalledAt = diskA.InstalledAt.AddMinutes(1) };
        store.Record([newerA, source]);
        Check("a newer update can still replace the conflicted ID", new ModSourceStore(path).Find("TEST.A") == newerA);
    }

    private sealed class FixtureResolver : IDownloadResolver
    {
        public Task<DownloadOffer> ResolveAsync(NexusDownloadRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(DownloadOffer.Direct(new Uri("https://fixture.invalid/download")));
    }

    private static async Task UnlabelledDownloadTests(string data, string mods, IModInstaller installer)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry("Pack/manifest.json").Open()))
            writer.Write("""{"Name":"Pack","UniqueID":"Demo.Unlabelled","Version":"1.0"}""");

        foreach (var valid in new[] { true, false })
        {
            var payload = valid ? buffer.ToArray() : "invalid archive"u8.ToArray();
            var folder = Path.Combine(data, "download-" + valid);
            using var http = new System.Net.Http.HttpClient(new StubHandler((_, _) =>
                new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    { Content = new System.Net.Http.ByteArrayContent(payload) }));
            using var queue = new DownloadQueue(new FixtureResolver(), new QueueStore(Path.Combine(folder, "queue.json")), http, folder);
            await queue.InitializeAsync();
            var finished = new TaskCompletionSource<DownloadJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.JobChanged += (_, job) => { if (!job.IsActive) finished.TrySetResult(job); };
            await queue.EnqueueAsync(new NexusDownloadRequest(1, 11, "Pack", "Pack", "1.0",
                NexusFileCategory.Unknown, payload.Length, null) { ExpectedUniqueId = "Demo.Unlabelled" });
            var job = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check($"unknown extension only promoted for a real ZIP ({valid})", job.State == DownloadState.Downloaded &&
                job.ExpectedUniqueId == "Demo.Unlabelled" && File.Exists(job.FilePath) &&
                Path.GetExtension(job.FilePath) == (valid ? ".zip" : ".download"));
            var plan = installer.CreatePlan(mods, [job.FilePath!], out _);
            Check($"unlabelled payload accepted by installer only for a real ZIP ({valid})",
                valid ? plan?.CanInstallMod("Demo.Unlabelled") == true : plan is null);
            if (plan is not null) installer.Discard(plan);
        }
    }
}
