using System.IO;
using System.Windows;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.Diagnostics;

/// <summary>离线页面预览。没有真实账号、磁盘队列、游戏路径或外部操作。</summary>
internal sealed class SimulationSession : INexusCatalog, INexusConnection, IDownloadQueue, IImageCache,
    IModSourceStore, IDisposable
{
    internal static readonly string[][] Scenarios =
    [
        ["正常", "加载中", "空结果", "404", "429", "超时", "断网", "缓存命中", "缓存未命中"],
        ["正常", "加载中", "未连接", "免费", "Premium", "nxm 过期"],
        ["全部", "等待", "下载中", "待安装", "安装中", "完成", "失败", "已取消"]
    ];
    private static readonly DownloadState[] States = [DownloadState.Waiting, DownloadState.Downloading,
        DownloadState.Downloaded, DownloadState.Installing, DownloadState.Done, DownloadState.Failed, DownloadState.Cancelled];
    private static readonly string[] Names = ["春日果园", "山谷夜灯", "海边小屋", "四季菜园", "乡间小路", "森林物语", "星光温室"];
    private readonly string _mode;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _token;
    private readonly NexusServices _services;
    private readonly List<DownloadJob> _jobs = [];
    private int _calls;
    public string Result { get; private set; }

    internal SimulationSession(string mode)
    {
        _token = _stop.Token;
        Result = _mode = mode;
        _services = NexusServices.CreatePreview(this,this,this,this,this);
    }

    internal DiscoverPageViewModel CreateDiscoverPage() =>
        new(_services, () => { }, () => { }, _ => { }, () => null,
            _ => Task.FromResult<string?>("仅供预览"), () => true);

    internal TasksPageViewModel CreateQueuePage()
    {
        var tasks = new TasksPageViewModel("", () => null, new AppSettings { NxmAutoInstall = false }, previewOnly: true);
        for (int i = 0; i < States.Length; i++)
        {
            if (_mode != "全部" && _mode != Scenarios[2][i+1]) continue;
            var state = States[i];
            _jobs.Add(new DownloadJob(Guid.NewGuid(), i + 1, 100 + i, Names[i], Names[i]+".zip", "1.2.0",
                NexusFileCategory.Main, 10000000, state switch
                {
                    DownloadState.Waiting or DownloadState.Cancelled => 0,
                    DownloadState.Downloading => 6240000,
                    _ => 10000000
                }, state, null, state == DownloadState.Failed ? "连接超时" : null, null,
                DateTimeOffset.Now, state == DownloadState.Done ? DateTimeOffset.Now : null, "zip")
                { AllowAutoInstall = false });
        }
        tasks.AttachDownloads(this);
        return tasks;
    }

    internal async Task ShowAsync(DiscoverPageViewModel page, bool detail)
    {
        if (detail)
        {
            if (_mode == "nxm 过期")
            {
                await page.OpenNxmAsync(new NxmLink("",NexusConstants.GameDomain, 1234, 101,"sample",1,null),true);
            }
            else await page.OpenModAsync(1234);
            return;
        }
        await page.SearchForTextAsync("");
        if (_mode is "缓存命中" or "缓存未命中")
        {
            var before = _calls;
            await page.SearchForTextAsync(_mode == "缓存命中" ? "" : "果园");
            Result = $"{_mode}   ·   第二次查询发起 {_calls - before} 次模拟请求";
        }
    }

    private async Task WaitAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _token);
        await Task.Delay(_mode == "加载中" ? Timeout.Infinite : 150,linked.Token).ConfigureAwait(false);
    }

    public async Task<NexusPage<NexusModSummary>> GetModsAsync(NexusModQuery query, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _calls);
        await WaitAsync(ct);
        var error = _mode switch
        {
            "404" => NexusErrorKind.NotFound, "429" => NexusErrorKind.RateLimited,
            "超时" => NexusErrorKind.Timeout, "断网" => NexusErrorKind.Offline, _ => (NexusErrorKind?)null
        };
        if (error.HasValue) throw new NexusException(error.Value,_mode);
        if (_mode == "空结果") return NexusPage<NexusModSummary>.Empty;
        var mods = Names.Select((name,i) => new NexusModSummary(1234+i,name,"Valley Studio",
            "为农场增添随季节变化的景观。","1.2.0",null,DateTimeOffset.Now,
            12000 + i*42, 630, "Buildings", ImageUrl(i), ImageUrl(i),false))
            .Where(m => !query.IsSearch || m.Name.Contains(query.SearchText!)).ToList();
        return new(mods,mods.Count);
    }

    private static string ImageUrl(int i) => $"https://preview.invalid/{i%3}.png";

    public async Task<NexusModDetail> GetModAsync(long id,CancellationToken ct=default)
    {
        await WaitAsync(ct);
        var index = (int)Math.Clamp(id-1234,0,Names.Length-1);
        return new(id,Names[index],"Valley Studio","为农场增添随季节变化的景观。","1.2.0",
            $"[b]四季景观[/b]\n[img]{ImageUrl(index+1)}[/img]\n[img]{ImageUrl(index+2)}[/img]",
            null,DateTimeOffset.Now, 12000,630,"Buildings",[], ImageUrl(index),ImageUrl(index),
            false,true,512, NexusRequirements.None,
            [new NexusModFile(101,id,Names[index],"1.2.0",NexusFileCategory.Main,"zip",524288,
                DateTimeOffset.Now,"",true,12000)]);
    }

    public Task<byte[]?> GetAsync(string? url,CancellationToken ct=default)
    {
        if (_token.IsCancellationRequested || ct.IsCancellationRequested) return Task.FromResult<byte[]?>(null);
        var asset = url == ImageUrl(0) ? "bg-stardew" : url == ImageUrl(1) ? "stardrop" : "chicken-walk-0";
        using var stream = Application.GetResourceStream(new Uri($"pack://application:,,,/ValleyLauncher.App;component/Assets/{asset}.png"))?.Stream;
        using var memory = new MemoryStream();
        stream?.CopyTo(memory);
        return Task.FromResult<byte[]?>(memory.ToArray());
    }

    public NexusConnectionState State => _mode == "未连接" ? NexusConnectionState.NotConnected : NexusConnectionState.Connected;
    public NexusUser? User => State == NexusConnectionState.Connected ? new(1,"Demo",_mode=="Premium") : null;
    public NexusRateLimitInfo RateLimit => NexusRateLimitInfo.Unknown;
    public event EventHandler? Changed { add { } remove { } }
    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<NexusConnectResult> ConnectAsync(string key,CancellationToken ct=default) => RefreshAsync(ct);
    public Task<NexusConnectResult> RefreshAsync(CancellationToken ct=default) =>
        Task.FromResult(NexusConnectResult.Fail(NexusErrorKind.Offline,"离线模拟"));
    public Task DisconnectAsync(CancellationToken ct=default) => Task.CompletedTask;
    public IReadOnlyList<DownloadJob> Jobs => _jobs;
    public DownloadTarget? Target { get; set; } = new(Guid.Empty,null);
    public string DownloadDirectory { get; set; } = "";
    public event EventHandler<DownloadJob>? JobChanged { add { } remove { } }
    public event EventHandler? JobsChanged;
    public Task<DownloadJob> EnqueueAsync(NexusDownloadRequest request,CancellationToken ct=default) =>
        Task.FromException<DownloadJob>(new InvalidOperationException("预览中不会下载文件"));
    public void Cancel(Guid id) => ChangeState(id,DownloadState.Cancelled);
    public Task RetryAsync(Guid id,CancellationToken ct=default) { ChangeState(id,DownloadState.Waiting); return Task.CompletedTask; }
    private void ChangeState(Guid id, DownloadState state)
    {
        int i = _jobs.FindIndex(j=>j.Id==id);
        if (i<0) return;
        _jobs[i] = _jobs[i] with { State=state, Error=null };
        JobsChanged?.Invoke(this,EventArgs.Empty);
    }
    public void Remove(Guid id) { _jobs.RemoveAll(j=>j.Id==id); JobsChanged?.Invoke(this,EventArgs.Empty); }
    public void MarkInstalling(Guid id) { }
    public void MarkInstalled(Guid id,bool success,string? error) { }
    public IReadOnlyList<ModSourceRecord> Load() => [];
    public ModSourceRecord? Find(string? id) => null;
    public void Record(IEnumerable<ModSourceRecord> records) { }
    public void Dispose()
    {
        if (_token.IsCancellationRequested) return;
        _stop.Cancel();
        _stop.Dispose();
    }
}
