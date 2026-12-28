namespace ValleyLauncher.App.Diagnostics;

// 每个实例只在自己的渲染线程更新。统计真实的回调间隔，慢放不改变计时基准。
internal sealed class FrameStatistics
{
    private double? _last;
    private double _elapsed;
    private long _intervals;
    public long SlowFrames { get; private set; }
    public double WorstMs { get; private set; }
    public double Fps => _elapsed <= 0 ? 0 : _intervals * 1000d / _elapsed;
    public bool HasSamples => _intervals > 0;

    public void Pause() => _last = null;

    // 返回是否刷新了最长间隔。只有刷新时才需要记录当时的页面。
    public bool Sample(double elapsedMs)
    {
        var previous = _last;
        _last = elapsedMs;
        if (previous is null || elapsedMs <= previous.Value) return false;
        var gap = elapsedMs - previous.Value;
        _intervals++;
        _elapsed += gap;
        if (gap > 1000d / 30) SlowFrames++;
        if (gap <= WorstMs) return false;
        WorstMs = gap;
        return true;
    }

    public string Summary => !HasSamples ? "暂无采样"
        : $"平均 {Fps:0.#} FPS   ·   最长 {WorstMs:0.0} ms   ·   慢帧 {SlowFrames} 次";
}
