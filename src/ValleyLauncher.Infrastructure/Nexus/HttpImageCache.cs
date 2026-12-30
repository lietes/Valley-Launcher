using System.Security.Cryptography;
using System.Text;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Nexus;

/// <summary>
/// Disk + memory cache for Nexus thumbnails. Uses a client that never carries the API key,
/// so thumbnails on third-party CDNs cannot leak credentials.
/// </summary>
public sealed class HttpImageCache : IImageCache
{
    private const long MaxImageBytes = 8L * 1024 * 1024;
    private const int GateStripeCount = 32;

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly int _memoryLimit;
    private readonly object _sync = new();
    private readonly Dictionary<string, byte[]> _memory = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly SemaphoreSlim[] _gates;

    public HttpImageCache(HttpClient http, string cacheDirectory, int memoryLimit = 128)
    {
        _http = http;
        _cacheDirectory = cacheDirectory;
        _memoryLimit = Math.Max(8, memoryLimit);
        _gates = new SemaphoreSlim[GateStripeCount];
        for (var i = 0; i < _gates.Length; i++)
        {
            _gates[i] = new SemaphoreSlim(1, 1);
        }
    }

    public async Task<byte[]?> GetAsync(string? url, CancellationToken cancellationToken = default)
    {
        if (!BbCodeParser.IsSafeUrl(url, out _))
        {
            return null;
        }

        var key = url!.Trim();
        if (TryGetMemory(key, out var cached))
        {
            return cached;
        }

        var path = PathFor(key);
        var gate = GateFor(key);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetMemory(key, out cached))
            {
                return cached;
            }

            var disk = await Task.Run(() => TryReadDisk(path, out var data) ? data : null,
                cancellationToken).ConfigureAwait(false);
            if (disk is not null)
            {
                Remember(key, disk);
                return disk;
            }

            var bytes = await DownloadAsync(key, cancellationToken).ConfigureAwait(false);
            if (bytes is null)
            {
                return null;
            }

            TryWriteDisk(path, bytes);
            Remember(key, bytes);
            return bytes;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxImageBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream(64 * 1024);
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxImageBytes)
                {
                    return null;
                }
            }

            return buffer.Length == 0 ? null : buffer.ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return null;
        }
    }

    private bool TryGetMemory(string key, out byte[]? bytes)
    {
        lock (_sync)
        {
            if (_memory.TryGetValue(key, out var found))
            {
                _order.Remove(key);
                _order.AddFirst(key);
                bytes = found;
                return true;
            }
        }

        bytes = null;
        return false;
    }

    private void Remember(string key, byte[] bytes)
    {
        lock (_sync)
        {
            _memory[key] = bytes;
            _order.Remove(key);
            _order.AddFirst(key);
            while (_order.Count > _memoryLimit && _order.Last is { } last)
            {
                _memory.Remove(last.Value);
                _order.RemoveLast();
            }
        }
    }

    private bool TryReadDisk(string path, out byte[] bytes)
    {
        bytes = [];
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxImageBytes)
            {
                return false;
            }

            bytes = File.ReadAllBytes(path);
            return bytes.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void TryWriteDisk(string path, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Caching is best-effort; the image is still displayed from memory.
        }
    }

    public int ClearCachedImages()
    {
        int removed = 0;
        lock (_sync)
        {
            _memory.Clear();
            _order.Clear();
        }
        var directory = new DirectoryInfo(_cacheDirectory);
        if (!directory.Exists) return 0;
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            directory.Parent?.Attributes.HasFlag(FileAttributes.ReparsePoint) == true)
            throw new IOException("图片缓存目录为链接，已停止清理。");
        foreach (var file in directory.EnumerateFiles("*.img", SearchOption.TopDirectoryOnly))
        {
            var stem = Path.GetFileNameWithoutExtension(file.Name);
            if (stem.Length != 40 || !stem.All(Uri.IsHexDigit) ||
                file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            file.Delete();
            removed++;
        }
        return removed;
    }

    private SemaphoreSlim GateFor(string key)
    {
        var hash = StringComparer.Ordinal.GetHashCode(key);
        return _gates[(hash & int.MaxValue) % _gates.Length];
    }

    private string PathFor(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Path.Combine(_cacheDirectory, Convert.ToHexString(hash)[..40] + ".img");
    }
}
