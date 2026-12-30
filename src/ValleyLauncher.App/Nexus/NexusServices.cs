using System.IO;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Downloads;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Nexus;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.App.Nexus;

/// <summary>
/// Composition root for the Nexus features. Preview construction accepts fakes so the
/// render-only verification tool never touches the network.
/// </summary>
public sealed class NexusServices : IDisposable
{
    private readonly NexusHttpClients? _http;

    private NexusServices(
        NexusHttpClients? http,
        INexusCatalog catalog,
        INexusConnection connection,
        IDownloadQueue downloads,
        IImageCache images,
        INxmHandler? nxm,
        IModSourceStore sources,
        NxmProtocolRegistry registry)
    {
        _http = http;
        Catalog = catalog;
        Connection = connection;
        Downloads = downloads;
        Images = images;
        Nxm = nxm;
        Sources = sources;
        Registry = registry;
    }

    public INexusCatalog Catalog { get; }

    public INexusConnection Connection { get; }

    public IDownloadQueue Downloads { get; }

    public IImageCache Images { get; }

    public INxmHandler? Nxm { get; }

    public IModSourceStore Sources { get; }

    public NxmProtocolRegistry Registry { get; }

    public static NexusServices Create(AppSettings settings, string dataDirectory)
    {
        var http = new NexusHttpClients();
        var restThrottle = new NexusRequestThrottle(TimeSpan.FromMilliseconds(200));
        var catalogThrottle = new NexusRequestThrottle();
        var rest = new NexusRestClient(http.Api, restThrottle);
        var connection = new NexusConnectionService(
            new DpapiSecretStore(Path.Combine(dataDirectory, "credentials.dat")),
            rest);
        var catalog = new NexusGraphQlCatalog(http.Api, catalogThrottle);
        var queue = new DownloadQueue(
            new DownloadResolver(connection, rest),
            new QueueStore(Path.Combine(dataDirectory, "downloads-queue.json")),
            http.Download,
            string.IsNullOrWhiteSpace(settings.DownloadDirectory)
                ? DefaultDownloadDirectory()
                : settings.DownloadDirectory);
        var sources = new ModSourceStore(Path.Combine(dataDirectory, "mod-sources.json"));
        var images = new HttpImageCache(http.Image, Path.Combine(dataDirectory, "cache", "images"));
        var nxm = new NxmHandler(catalog, queue, connection);
        return new NexusServices(http, catalog, connection, queue, images, nxm, sources, new NxmProtocolRegistry());
    }

    public static NexusServices CreatePreview(
        INexusCatalog catalog,
        INexusConnection connection,
        IDownloadQueue downloads,
        IImageCache images,
        IModSourceStore sources)
    {
        return new NexusServices(null, catalog, connection, downloads, images, null, sources, new NxmProtocolRegistry());
    }

    public static string DefaultDownloadDirectory()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(profile, "Downloads", "ValleyLauncher");
    }

    public void Dispose()
    {
        if (Downloads is IDisposable disposable)
        {
            disposable.Dispose();
        }

        _http?.Dispose();
    }
}
