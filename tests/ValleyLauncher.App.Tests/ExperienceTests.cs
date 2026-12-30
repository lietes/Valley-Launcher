using System.IO;
using System.Net.Http;
using System.Text.Json;
using ValleyLauncher.App.Theme;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Core.Theming;
using ValleyLauncher.Infrastructure.Downloads;
using ValleyLauncher.Infrastructure.Game;
using ValleyLauncher.Infrastructure.Nexus;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.App.Tests;

internal static partial class Program
{
    private static void ExperienceTests(string root)
    {
        var store = new SettingsStore(root);
        var prefs = store.Load();
        Check(store.NeedsWelcome && !prefs.InstallNoticeAccepted && prefs.StartupIntro == IntroStyle.Circle,
            "new installation uses distribution defaults and welcome");
        var mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        prefs.ModsPath = mods;
        store.Save(prefs);
        var reloaded = store.Load();
        Check(store.NeedsWelcome && reloaded.ModsPath == mods, "auto-detect save preserves pending welcome");
        reloaded.WelcomeCompleted = true;
        reloaded.InstallNoticeAccepted = true;
        reloaded.ModFolderView = true;
        store.Save(reloaded);
        using (var file = JsonDocument.Parse(File.ReadAllText(store.FilePath)))
            Check(!file.RootElement.TryGetProperty("palette", out _) &&
                file.RootElement.GetProperty("modFolderView").GetBoolean(), "user file contains only overrides");
        prefs = store.Load();
        Check(!store.NeedsWelcome && prefs.InstallNoticeAccepted && prefs.ModFolderView, "first-use choices survive restart");

        var settings = new SettingsPageViewModel(prefs, new PreviewTheme(), () => store.Save(prefs),
            () => { }, new GameLocator(), root, allowAutoDetect:false);
        for (int i = 0; i < 9; ++i) settings.RegisterSettingsClick();
        Check(!settings.DeveloperToolsVisible && !settings.DebugMode, "developer tools start hidden");
        Check(settings.RegisterSettingsClick() && settings.DebugMode && settings.DeveloperToolsVisible, "ten clicks unlock developer mode");
        prefs.NxmAutoInstall = false;
        var reset = settings.RunDataToolAsync("settings");
        Until(() => reset.IsCompleted);
        Check(reset.Result.Contains("恢复") && !prefs.ModFolderView && !prefs.InstallNoticeAccepted && prefs.NxmAutoInstall
            && prefs.ModsPath == mods && prefs.DebugMode && prefs.WelcomeCompleted == true, "reset keeps paths and onboarding");
        settings.DiagnosticReport = () => "test";
        File.WriteAllText(Path.Combine(root,"launch.log"),"[2026-02-02 10:25:15] 已启动 path-private test-key\n");
        var report = Path.Combine(root,"out.txt");
        var exporting = settings.ExportDiagnosticLogAsync(report);
        Until(() => exporting.IsCompleted);
        exporting.GetAwaiter().GetResult();
        var exported = File.ReadAllText(report);
        Check(exported.Contains("已启动") && !exported.Contains("path-private") && !exported.Contains("test-key"),
            "diagnostic export drops raw launch arguments");

        File.WriteAllText(store.FilePath, """{"GamePath":"legacy","showStartupIntro":false,"nxmAutoInstall":false}""");
        prefs = store.Load();
        Check(!store.NeedsWelcome && prefs.GamePath == "legacy" && prefs.StartupIntro == IntroStyle.Off &&
            !prefs.NxmAutoInstall, "legacy settings keep existing choices and skip welcome");
        File.WriteAllText(store.FilePath, """{"nxmAutoInstall":"broken"}""");
        prefs = store.Load();
        store.Save(prefs);
        Check(store.ReadError != null && !store.NeedsWelcome && !prefs.NxmAutoInstall &&
            File.ReadAllText(store.FilePath).Contains("broken"), "corrupt overrides are preserved");

        var page = Page(mods);
        page.Scan();
        var management = new ManagementPageViewModel(page);
        Check(management.NavTitle == "管理" && management.ShowingOverview && !management.ShowingMods && page.Title == "我的模组",
            "management opens on overview hub");
        management.OpenSectionCommand.Execute(ManagementPageViewModel.ModsIndex);
        Check(management.ShowingMods && management.SelectedIndex == ManagementPageViewModel.ModsIndex,
            "overview row opens installed mods and syncs top nav");
        page.Query = "Kent";
        management.SelectedIndex = ManagementPageViewModel.SavesIndex;
        Check(management.ShowingSaves && !management.ShowingMods, "saves is a separate management section");
        management.SelectedIndex = ManagementPageViewModel.OverviewIndex;
        Check(management.ShowingOverview && !management.ShowingSaves, "top nav returns to overview");
        management.OpenSectionCommand.Execute(ManagementPageViewModel.ModsIndex);
        Check(management.ShowingMods && management.Mods.Query == "Kent", "switching sections keeps the mod search");
        var asked = false;
        page.AcceptInstallNotice = () => { asked = true; return false; };
        var blocked = page.ImportAsync(["no-such.zip"], null);
        Until(() => blocked.IsCompleted);
        Check(asked && blocked.Result.Status == InstallStatus.Cancelled && !page.IsImportBusy &&
            !Directory.EnumerateFileSystemEntries(mods).Any(), "declining first install leaves disk unchanged");

        var model = new NexusModDetail(2400, "Test", "Author", "", "1.0",
            "[img]https://preview.invalid/b.png[/img]", null, null, 0, 0, "", [],
            null, "https://preview.invalid/cover.png", false, true, 0, NexusRequirements.None, []);
        var detail = new ModDetailViewModel(model, new TestConnection(), new TestQueue(), _ => { },
            () => { }, () => { }, () => { }, _ => Task.FromResult<string?>(null));
        Check(detail.ModNumber == "2400" && detail.WebUrl == "https://www.nexusmods.com/stardewvalley/mods/2400",
            "detail exposes unformatted ID and canonical Nexus link");
        Check(detail.ThumbnailUrl == "https://preview.invalid/cover.png" &&
            detail.DescriptionBlocks.OfType<BbcImageBlock>().Any(b => b.Url == "https://preview.invalid/b.png"),
            "description images stay in the body alongside the original cover");

        using var http = new HttpClient();
        var cache = Directory.CreateDirectory(Path.Combine(root,"cache","images")).FullName;
        File.WriteAllText(Path.Combine(cache, new string('A',40)+".img"), "sample");
        File.WriteAllText(Path.Combine(cache,"keep.img"), "not cache");
        var images = new HttpImageCache(http,cache);
        Check(images.ClearCachedImages()==1 && File.Exists(Path.Combine(cache,"keep.img")), "clear only named cache files");

        var queueStore = new QueueStore(Path.Combine(root,"queue.json"));
        var job = new DownloadJob(Guid.NewGuid(),1,1,"demo","demo.zip","1",NexusFileCategory.Main,
            10,0,DownloadState.Cancelled,null,null,null,DateTimeOffset.Now,null);
        Check(queueStore.Save([job]), "seed temporary download job");
        using var queue = new DownloadQueue(new UnusedResolver(), queueStore,http,root);
        Check(queue.ResetIdleQueue()!=null,"queue reset refused before initialization");
        queue.InitializeAsync().GetAwaiter().GetResult();
        Check(queue.Jobs.Count==1 && queue.ResetIdleQueue()==null && queue.Jobs.Count==0 &&
            new QueueStore(queueStore.FilePath).Load().Count==0,"idle queue reset updates memory and disk");
    }

    private sealed class PreviewTheme : IThemeApplier
    {
        public bool IsDark => false;
        public void Apply() { }
    }
    private sealed class UnusedResolver : IDownloadResolver
    {
        public Task<DownloadOffer> ResolveAsync(NexusDownloadRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected network operation");
    }
}
