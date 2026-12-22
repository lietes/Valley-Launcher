namespace ValleyLauncher.Core.Nexus;

public interface IImageCache
{
    /// <summary>Returns cached or freshly downloaded image bytes; null when unavailable.</summary>
    Task<byte[]?> GetAsync(string? url, CancellationToken cancellationToken = default);
}
