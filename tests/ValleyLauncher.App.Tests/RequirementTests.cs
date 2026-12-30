using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.Tests;

internal static partial class Program
{
    private static void RequirementTests()
    {
        var queue = new TestQueue();
        var opened = 0;
        Guid? installed = null;
        var reqs = new NexusRequirements([new NexusRequirement(2, "Library", null, null, false)], [], true);
        var parent = new NexusModDetail(1, "Test", "Author", "", "1.0", "", null, null, 0, 0, "", [], null, null,
            false, true, 0, reqs, []);
        var dependency = parent with { ModId = 2, Name = "Library", Requirements = NexusRequirements.None };
        var vm = new ModDetailViewModel(parent, new TestConnection(), queue, _ => { }, () => { }, () => { }, () => { },
            id => { installed = id; return Task.FromResult<string?>(null); },
            openRequirementMod: _ => { opened++; return Task.CompletedTask; },
            loadModDetail: _ => Task.FromResult(dependency));
        var row = vm.RequirementRows.Single();
        row.SetInstallState(RequirementInstallState.Installed, "v1.0", SemanticVersion.Parse("2.0"));
        var good = new DownloadJob(Guid.NewGuid(), 2, 8, "Library", "good", "v2.0", NexusFileCategory.Main, 4, 4,
            DownloadState.Downloaded, "good.zip", null, null, DateTimeOffset.UtcNow, null, "zip");
        var old = good with { Id = Guid.NewGuid(), FileId = 7, CreatedAt = good.CreatedAt.AddMinutes(1), FileVersion = "1.5" };
        queue.Jobs = [old, good with { FileVersion = "??" }, good with { Category = NexusFileCategory.OldVersion },
            good with { Category = NexusFileCategory.Optional }, good with { FilePath = "bad.7z" },
            good with { ModId = 22 }, good with { RequiresFileConfirmation = true },
            good with { FileVersion = "2.0-beta" }, old with { State = DownloadState.Downloading }];
        vm.RefreshRequirementJobs();
        Check(row.ActiveJob == null && row.ActionButtonText == "更新", "reject old, unknown, variant, prerelease and non-ZIP jobs");
        queue.Jobs = [good, old];
        vm.RefreshRequirementJobs();
        vm.InstallRequirementCommand.Execute(row);
        Check(installed == good.Id && row.ActionButtonText == "安装更新", "reuse suitable ZIP even when the latest task is too old");

        installed = null;
        queue.Jobs = [old];
        var file = new NexusModFile(3, 2, "Library", "1.5", NexusFileCategory.Main, "zip", 5, null, "", true, 0);
        dependency = dependency with { Files = [file, file with { FileId = 4, Version = "2.2", Primary = false }] };
        vm.InstallRequirementCommand.Execute(row);
        Until(() => !row.IsBusy);
        Check(installed == null && queue.Request?.FileId == 4 && !row.RowStatusIsError,
            "click rechecks live queue and skips too-old primary in favor of compatible main");
        Check(!row.ActionButtonEnabled && row.ActiveJob?.FileId == 4, "selected file tracks the task just enqueued");
        queue.Jobs = [];
        vm.RefreshRequirementJobs();
        queue.Request = null;
        dependency = dependency with { Files = [file, file with { FileId = 5, Version = "unknown" }] };
        vm.InstallRequirementCommand.Execute(row);
        Until(() => !row.IsBusy);
        Check(opened == 1 && installed == null && queue.Request == null, "no compatible download opens manual selection");
        queue.Jobs = [good with { Category = NexusFileCategory.Update, State = DownloadState.Downloading }];
        vm.RefreshRequirementJobs();
        Check(!row.ActionButtonEnabled && row.ActiveJob != null, "valid in-flight update prevents duplicate installation");
        row.SetInstallState(RequirementInstallState.NotInstalled, null);
        queue.Jobs = [old];
        vm.RefreshRequirementJobs();
        Check(row.ActiveJob == old && row.ActionButtonText == "立即安装", "no minimum retains normal manual ZIP reuse");
    }

    private sealed class TestConnection : INexusConnection
    {
        public NexusConnectionState State => NexusConnectionState.Connected;
        public NexusUser? User => new(1, "Test", true);
        public NexusRateLimitInfo RateLimit => NexusRateLimitInfo.Unknown;
        public event EventHandler? Changed { add { } remove { } }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<NexusConnectResult> ConnectAsync(string key, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NexusConnectResult> RefreshAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestQueue : IDownloadQueue
    {
        public IReadOnlyList<DownloadJob> Jobs { get; set; } = [];
        public NexusDownloadRequest? Request { get; set; }
        public event EventHandler<DownloadJob>? JobChanged { add { } remove { } }
        public event EventHandler? JobsChanged { add { } remove { } }
        public string DownloadDirectory { get; set; } = "";
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<DownloadJob> EnqueueAsync(NexusDownloadRequest request, CancellationToken ct = default)
        {
            Request = request;
            var job = new DownloadJob(Guid.NewGuid(), request.ModId, request.FileId, request.ModName, request.FileName,
                request.FileVersion, request.Category, request.ExpectedBytes, 0, DownloadState.Waiting,
                null, null, null, DateTimeOffset.UtcNow, null, request.Extension);
            Jobs = [.. Jobs, job];
            return Task.FromResult(job);
        }
        public Task RetryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public void Cancel(Guid id) { }
        public void Remove(Guid id) { }
        public void MarkInstalling(Guid id) { }
        public void MarkInstalled(Guid id, bool success, string? error) { }
    }
}
