using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Downloads;
using ValleyLauncher.Infrastructure.Game;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Nexus;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.Tests;

internal static partial class Program
{
    private static async Task AuditFixTests()
    {
        await N2_ApiNoAutoRedirectTests();
        await N3_DownloadNoDecompressionTests();
        await N4_DisposePreservesPartTests();
        await N5_TimeoutAndOfflineMappingTests();
        await N6_ConnectionStateAndRaceTests();
        await N7_ImageCacheTimeoutTests();
        await N8_NonObjectJsonResilienceTests();
        await N10_ThrottleClampAndFastFailTests();
        N11_RegistryRestoreReturnsPreviousCommandTests();
        L4_BackslashZipDirectoryTests();
        L5_UniquePathAvoidsDisabledPeerTests();
        L6_GameLauncherSingleLineLogTests();
        L7_GameLocatorTrailingSlashTests();
        await DeepSeek1_AutoInstallFlagPersistenceTests();
        await DeepSeek3_MissingDownloadedFileRecoveryTests();
        FileDescriptionHtmlCleanupTests();
        DisabledModSkipsDependencyIssuesTests();
        await SmapiUpdaterTests();
        NexusCategoriesAndQueryTests();
        NexusRequirementVersionParserAndUpdateKeyTests();
    }

    private static async Task N2_ApiNoAutoRedirectTests()
    {
        using var targetListener = new TcpListener(IPAddress.Loopback, 0);
        targetListener.Start();
        var targetPort = ((IPEndPoint)targetListener.LocalEndpoint).Port;
        var targetHit = 0;

        using var sourceListener = new TcpListener(IPAddress.Loopback, 0);
        sourceListener.Start();
        var sourcePort = ((IPEndPoint)sourceListener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var targetTask = Task.Run(async () =>
        {
            try
            {
                using var client = await targetListener.AcceptTcpClientAsync(cts.Token);
                Interlocked.Increment(ref targetHit);
                await using var stream = client.GetStream();
                var resp = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray();
                await stream.WriteAsync(resp, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
        });

        var sourceTask = Task.Run(async () =>
        {
            using var client = await sourceListener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            var buf = new byte[2048];
            _ = await stream.ReadAsync(buf, cts.Token);
            var body = $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{targetPort}/steal\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(body), cts.Token);
        });

        using var clients = new NexusHttpClients();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{sourcePort}/v1/users/validate.json");
        req.Headers.TryAddWithoutValidation("apikey", "secret-key-n2-test");
        using var resp = await clients.Api.SendAsync(req, cts.Token);
        await sourceTask;
        await Task.Delay(50);
        cts.Cancel();
        try { await targetTask; } catch { }

        Equal("N2 api does not follow 302 redirect", HttpStatusCode.Found, resp.StatusCode);
        Equal("N2 redirect target never receives apikey", 0, targetHit);
    }

    private static async Task N3_DownloadNoDecompressionTests()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string? rawRequest = null;

        byte[] gzBytes;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gz.Write(new byte[512]);
            }

            gzBytes = ms.ToArray();
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            var buf = new byte[4096];
            var read = await stream.ReadAsync(buf, cts.Token);
            rawRequest = Encoding.ASCII.GetString(buf, 0, read);
            var headers = $"HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: {gzBytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cts.Token);
            await stream.WriteAsync(gzBytes, cts.Token);
        });

        using var clients = new NexusHttpClients();
        using var resp = await clients.Download.GetAsync($"http://127.0.0.1:{port}/mod.zip", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        var received = await resp.Content.ReadAsByteArrayAsync(cts.Token);
        await serverTask;

        Check("N3 download omits Accept-Encoding gzip", !(rawRequest ?? string.Empty).Contains("Accept-Encoding", StringComparison.OrdinalIgnoreCase), rawRequest);
        Equal("N3 download preserves Content-Length on gzip", (long)gzBytes.Length, resp.Content.Headers.ContentLength ?? -1L);
        Equal("N3 download keeps raw bytes intact", gzBytes.Length, received.Length);
    }

    private static async Task N4_DisposePreservesPartTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "n4-dispose")).FullName;
        var storePath = Path.Combine(dir, "queue.json");
        var store = new QueueStore(storePath);
        var chunkWritten = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var http = new HttpClient(new SlowStreamHandler(chunkWritten, totalBytes: 65536, initialBytes: 16384));
        var queue = new DownloadQueue(new FixtureResolver(), store, http, dir);
        await queue.InitializeAsync();
        var job = await queue.EnqueueAsync(new NexusDownloadRequest(2400, 999, "N4Mod", "N4Mod.zip", "1.0", NexusFileCategory.Main, 65536, "zip"));

        await chunkWritten.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Give DownloadQueue a short window to flush the first chunk to disk before Dispose().
        var partPath = Path.Combine(dir, $".vl-{job.Id:N}-2400-999.part");
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && (!File.Exists(partPath) || new FileInfo(partPath).Length < 16384))
        {
            await Task.Delay(20);
        }

        queue.Dispose();
        await Task.Delay(150);

        Check("N4 dispose keeps .part file on disk", File.Exists(partPath) && new FileInfo(partPath).Length >= 16384);
        var persisted = new QueueStore(storePath).Load().Single(j => j.Id == job.Id);
        Check("N4 dispose does not mark job Cancelled", persisted.State != DownloadState.Cancelled, persisted.State.ToString());
        Check("N4 dispose preserves BytesReceived", persisted.BytesReceived >= 16384, persisted.BytesReceived.ToString());

        using var nextSession = new DownloadQueue(new ThrowingResolver(), new QueueStore(storePath), new HttpClient(), dir);
        await nextSession.InitializeAsync();
        var recovered = nextSession.Jobs.Single(j => j.Id == job.Id);
        Equal("N4 next session recovers interrupted job to retryable Failed", DownloadState.Failed, recovered.State);
        Check("N4 next session keeps .part for Range resume", File.Exists(partPath));
    }

    private static async Task N5_TimeoutAndOfflineMappingTests()
    {
        var offlineClient = new NexusRestClient(
            new HttpClient(new FaultHandler((_, _) => throw new HttpRequestException("dns failed"))),
            new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await offlineClient.ValidateAsync("valid-key-123456", CancellationToken.None);
            Check("N5 rest offline throws NexusException", false);
        }
        catch (NexusException ex)
        {
            Equal("N5 rest offline maps to Offline", NexusErrorKind.Offline, ex.Kind);
        }

        using var timeoutHttp = new HttpClient(new FaultHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return JsonResponse("{}");
        }))
        { Timeout = TimeSpan.FromMilliseconds(80) };

        var timeoutRest = new NexusRestClient(timeoutHttp, new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await timeoutRest.ValidateAsync("valid-key-123456", CancellationToken.None);
            Check("N5 rest timeout throws NexusException", false);
        }
        catch (NexusException ex)
        {
            Equal("N5 rest timeout maps to Timeout", NexusErrorKind.Timeout, ex.Kind);
        }

        var credPath = Path.Combine(_root, "n5-conn", "credentials.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(credPath)!);
        var conn = new NexusConnectionService(new DpapiSecretStore(credPath), timeoutRest);
        var result = await conn.ConnectAsync("valid-key-123456", CancellationToken.None);
        Check("N5 connection timeout returns Timeout fail instead of throwing", !result.Success && result.Kind == NexusErrorKind.Timeout, result.Kind.ToString());

        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();
        var threwCanceled = false;
        try
        {
            await conn.ConnectAsync("valid-key-123456", callerCts.Token);
        }
        catch (OperationCanceledException)
        {
            threwCanceled = true;
        }
        Check("N5 caller cancellation still throws OperationCanceledException", threwCanceled);
    }

    private static async Task N6_ConnectionStateAndRaceTests()
    {
        if (!OperatingSystem.IsWindows())
        {
            Check("N6 skipped on non-windows", true);
            return;
        }

        var dir = Directory.CreateDirectory(Path.Combine(_root, "n6-race")).FullName;
        var store = new DpapiSecretStore(Path.Combine(dir, "credentials.dat"));
        var releaseRefresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockKeyA = false;
        var blockKeyC = false;
        var releaseDisconnectRefresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectRefreshEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var http = new HttpClient(new FaultHandler(async (req, ct) =>
        {
            var key = req.Headers.TryGetValues("apikey", out var vals) ? vals.FirstOrDefault() : null;
            if (key == "valid-key-aaaaaa")
            {
                if (blockKeyA)
                {
                    refreshEntered.TrySetResult(true);
                    await releaseRefresh.Task.WaitAsync(ct);
                }
                return JsonResponse("""{"user_id":1,"name":"UserA","is_premium":false}""");
            }

            if (key == "valid-key-cccccc")
            {
                if (blockKeyC)
                {
                    disconnectRefreshEntered.TrySetResult(true);
                    await releaseDisconnectRefresh.Task.WaitAsync(ct);
                }
                return JsonResponse("""{"user_id":3,"name":"UserC","is_premium":true}""");
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"message":"invalid api key"}""", Encoding.UTF8, "application/json")
            };
        }));

        var rest = new NexusRestClient(http, new NexusRequestThrottle(TimeSpan.Zero));
        var conn = new NexusConnectionService(store, rest);

        var okA = await conn.ConnectAsync("valid-key-aaaaaa");
        Check("N6 initial connect succeeds", okA.Success && conn.State == NexusConnectionState.Connected);

        // Part 1: mistyped new key must NOT invalidate an already-connected account.
        var bad = await conn.ConnectAsync("wrong-key-bbbbbb");
        Check("N6 bad new key keeps Connected state", !bad.Success && conn.State == NexusConnectionState.Connected && conn.User?.Name == "UserA");
        Equal("N6 bad new key keeps original disk key", "valid-key-aaaaaa", store.Load()?.ApiKey);

        // Part 2: stale RefreshAsync for UserA must NOT overwrite newly connected UserC.
        blockKeyA = true;
        var staleRefresh = conn.RefreshAsync();
        await refreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var okC = await conn.ConnectAsync("valid-key-cccccc");
        Check("N6 connect new key succeeds during refresh", okC.Success && conn.User?.Name == "UserC");
        releaseRefresh.SetResult(true);
        _ = await staleRefresh;

        Equal("N6 stale refresh does not overwrite UserC in memory", "UserC", conn.User?.Name);
        var diskAfterRace = store.Load();
        Check("N6 stale refresh does not mix key/user on disk",
            diskAfterRace is { ApiKey: "valid-key-cccccc", UserName: "UserC", IsPremium: true },
            $"{diskAfterRace?.ApiKey}/{diskAfterRace?.UserName}/{diskAfterRace?.IsPremium}");

        // Part 3: stale RefreshAsync must NOT resurrect credentials.dat after DisconnectAsync.
        blockKeyC = true;
        var staleBeforeDisconnect = conn.RefreshAsync();
        await disconnectRefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await conn.DisconnectAsync();
        releaseDisconnectRefresh.SetResult(true);
        _ = await staleBeforeDisconnect;

        Equal("N6 disconnect state stays NotConnected", NexusConnectionState.NotConnected, conn.State);
        Check("N6 stale refresh does not resurrect deleted credentials.dat", !store.Exists);
    }

    private static async Task N7_ImageCacheTimeoutTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "n7-img")).FullName;
        using var http = new HttpClient(new FaultHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("slow"))
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) };
        }))
        { Timeout = TimeSpan.FromMilliseconds(80) };

        var cache = new HttpImageCache(http, dir);
        var slow = await cache.GetAsync("https://img.test/slow.png", CancellationToken.None);
        Check("N7 single image timeout returns null instead of throwing", slow is null);
        var fast = await cache.GetAsync("https://img.test/fast.png", CancellationToken.None);
        Check("N7 subsequent image still loads after earlier timeout", fast is { Length: 4 });
    }

    private static async Task N8_NonObjectJsonResilienceTests()
    {
        var cases = new[]
        {
            ("graphql data null", """{"data":null}"""),
            ("graphql errors extensions null", """{"errors":[{"message":"boom","extensions":null}],"data":null}"""),
            ("graphql root array", """[]""")
        };
        foreach (var (label, json) in cases)
        {
            var cat = new NexusGraphQlCatalog(
                new HttpClient(new StubHandler((_, _) => JsonResponse(json))),
                new NexusRequestThrottle(TimeSpan.Zero));
            try
            {
                await cat.GetModsAsync(NexusModQuery.Browse(NexusModSort.Popular, 0, 5));
                Check("N8 " + label + " throws NexusException", false);
            }
            catch (NexusException)
            {
                Check("N8 " + label + " throws NexusException (no InvalidOperationException)", true);
            }
        }

        // Detail payload with null gameExpansion and null requirement node must succeed cleanly.
        var detailJson = """
            {"data":{"mod":{"modId":1,"name":"M","author":"A","summary":"S","version":"1.0","description":"","downloads":1,"endorsements":1,"category":"C","tags":[null,{"name":"tag1"}],"adultContent":false,"directDownloadEnabled":false,"fileSize":0,"modRequirements":{"nexusRequirements":{"totalCount":1,"nodes":[null]},"dlcRequirements":[null,{"notes":"n","gameExpansion":null}]}},"files":[null]}}
            """;
        var detailCat = new NexusGraphQlCatalog(
            new HttpClient(new StubHandler((_, _) => JsonResponse(detailJson))),
            new NexusRequestThrottle(TimeSpan.Zero));
        var detail = await detailCat.GetModAsync(1);
        Equal("N8 detail skips null nodes cleanly", "M", detail.Name);

        // REST non-object bodies
        var rest401 = new NexusRestClient(
            new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("\"bad key\"", Encoding.UTF8, "application/json")
            })),
            new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await rest401.ValidateAsync("valid-key-123456", CancellationToken.None);
            Check("N8 rest string error throws NexusException", false);
        }
        catch (NexusException ex)
        {
            Equal("N8 rest string error maps Unauthorized", NexusErrorKind.Unauthorized, ex.Kind);
        }

        var restNull = new NexusRestClient(
            new HttpClient(new StubHandler((_, _) => JsonResponse("null"))),
            new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await restNull.ValidateAsync("valid-key-123456", CancellationToken.None);
            Check("N8 rest null validate throws NexusException", false);
        }
        catch (NexusException ex)
        {
            Equal("N8 rest null validate maps InvalidResponse", NexusErrorKind.InvalidResponse, ex.Kind);
        }
    }

    private static async Task N10_ThrottleClampAndFastFailTests()
    {
        var throttleA = new NexusRequestThrottle(TimeSpan.Zero);
        var throttleB = new NexusRequestThrottle(TimeSpan.Zero);

        throttleA.ReportRateLimited(TimeSpan.FromSeconds(5_000_000));
        var remaining = (throttleA.BlockedUntil ?? DateTimeOffset.UtcNow) - DateTimeOffset.UtcNow;
        Check("N10 huge Retry-After clamped to <=15m", remaining > TimeSpan.FromMinutes(14) && remaining <= TimeSpan.FromMinutes(15).Add(TimeSpan.FromSeconds(2)), remaining.ToString());

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await throttleA.ExecuteAsync(_ => Task.FromResult(1), CancellationToken.None);
            Check("N10 long block fast-fails with RateLimited", false);
        }
        catch (NexusException ex)
        {
            sw.Stop();
            Check("N10 long block fast-fails immediately (<500ms)", ex.Kind == NexusErrorKind.RateLimited && sw.ElapsedMilliseconds < 500, $"ms={sw.ElapsedMilliseconds}");
        }

        var bResult = await throttleB.ExecuteAsync(_ => Task.FromResult(42), CancellationToken.None);
        Equal("N10 separate throttle unaffected by throttleA block", 42, bResult);

        // Extreme x-rl-daily-reset header must not throw ArgumentOutOfRangeException.
        var rest = new NexusRestClient(
            new HttpClient(new StubHandler((_, _) =>
            {
                var r = JsonResponse("""{"user_id":7,"name":"T","is_premium":false}""");
                r.Headers.Add("x-rl-daily-reset", "9999999999999");
                return r;
            })),
            new NexusRequestThrottle(TimeSpan.Zero));
        var val = await rest.ValidateAsync("valid-key-123456", CancellationToken.None);
        Check("N10 extreme x-rl-daily-reset ignored safely", val.RateLimit.DailyReset is null);
    }

    private static void N11_RegistryRestoreReturnsPreviousCommandTests()
    {
        if (!OperatingSystem.IsWindows())
        {
            Check("N11 skipped on non-windows", true);
            return;
        }

        var root = "Software\\ValleyLauncherTests-N11-" + Guid.NewGuid().ToString("N");
        var registry = new NxmProtocolRegistry(root);
        var exeA = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var exeB = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        try
        {
            Check("N11 enable A", registry.Enable(exeA).Success);
            var enableB = registry.Enable(exeB);
            Check("N11 enable B records previous", enableB.Success && !string.IsNullOrWhiteSpace(enableB.PreviousCommand));
            var restore = registry.Disable(enableB.PreviousCommand, exeB);
            Check("N11 disable returns previousCommand when restoring",
                restore.Success && (restore.PreviousCommand ?? string.Empty).Contains("notepad", StringComparison.OrdinalIgnoreCase),
                restore.PreviousCommand ?? "<null>");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(root, false); } catch { }
        }
    }

    private static void L4_BackslashZipDirectoryTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "l4-zip")).FullName;
        var mods = Directory.CreateDirectory(Path.Combine(dir, "Mods")).FullName;
        var zipPath = Path.Combine(dir, "backslash.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntry(@"BackslashMod\");
            zip.CreateEntry("__MACOSX/");
            using (var w = new StreamWriter(zip.CreateEntry("__MACOSX/._manifest.json").Open()))
                w.Write("junk");
            using (var w = new StreamWriter(zip.CreateEntry(@"BackslashMod\manifest.json").Open()))
                w.Write("""{"Name":"BackslashMod","UniqueID":"Test.Backslash","Version":"1.0.0"}""");
        }

        var installer = new ModInstaller(new ModScanner());
        var plan = installer.CreatePlan(mods, [zipPath], out var error);
        Check("L4 backslash directory entry zip creates valid plan", plan is { NewCount: 1 }, error);
        if (plan is not null)
        {
            var result = installer.Execute(plan);
            Check("L4 backslash zip executes cleanly", result.Success && Directory.Exists(Path.Combine(mods, "BackslashMod")) && !Directory.Exists(Path.Combine(mods, "__MACOSX")));
        }
    }

    private static void L5_UniquePathAvoidsDisabledPeerTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "l5-peer")).FullName;
        var mods = Directory.CreateDirectory(Path.Combine(dir, "Mods")).FullName;
        var disabledExisting = Directory.CreateDirectory(Path.Combine(mods, ".SharedFolder")).FullName;
        File.WriteAllText(Path.Combine(disabledExisting, "manifest.json"),
            """{"Name":"SharedFolder","UniqueID":"Test.OldMod","Version":"1.0.0"}""");

        var zipPath = Path.Combine(dir, "new.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("SharedFolder/manifest.json").Open()))
            w.Write("""{"Name":"SharedFolder","UniqueID":"Test.NewMod","Version":"2.0.0"}""");

        var scanner = new ModScanner();
        var installer = new ModInstaller(scanner);
        var enabler = new ModEnabler();
        var plan = installer.CreatePlan(mods, [zipPath], out var error);
        Check("L5 plan avoids .SharedFolder peer", plan is { NewCount: 1 } &&
            !string.Equals(Path.GetFileName(plan.Items[0].TargetFolder), "SharedFolder", StringComparison.OrdinalIgnoreCase),
            plan?.Items.FirstOrDefault()?.TargetFolder ?? error);

        if (plan is not null)
        {
            var res = installer.Execute(plan);
            Check("L5 install succeeds", res.Success);
            var scan = scanner.Scan(mods);
            var newMod = scan.Mods.Single(m => m.UniqueId == "Test.NewMod");
            var oldMod = scan.Mods.Single(m => m.UniqueId == "Test.OldMod");
            Check("L5 can disable newly installed mod without colliding with .SharedFolder", enabler.TrySetEnabled(newMod, false, out var e1), e1);
            Check("L5 can enable pre-existing .SharedFolder without colliding", enabler.TrySetEnabled(oldMod, true, out var e2), e2);
        }
    }

    private static void L6_GameLauncherSingleLineLogTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "l6-log")).FullName;
        var fakeGame = Directory.CreateDirectory(Path.Combine(dir, "Game")).FullName;
        var launcher = new GameLauncher(dir);
        var outcome = launcher.Launch(new GameInstallation(true, fakeGame, null, null, null, null, null), useSmapi: false);
        Equal("L6 missing exe returns NotFound", LaunchStatus.NotFound, outcome.Status);

        var lines = File.ReadAllLines(Path.Combine(dir, "launch.log"));
        Equal("L6 log writes strictly single line per event", 1, lines.Length);
        Check("L6 log starts with timestamp bracket", lines[0].StartsWith('['));
    }

    private static void L7_GameLocatorTrailingSlashTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "l7-locator")).FullName;
        var gameDir = Directory.CreateDirectory(Path.Combine(dir, "Stardew Valley")).FullName;
        var modsDir = Directory.CreateDirectory(Path.Combine(gameDir, "Mods")).FullName;
        File.WriteAllText(Path.Combine(gameDir, "Stardew Valley.exe"), string.Empty);

        var locator = new GameLocator();
        var plain = locator.Inspect(modsDir);
        var trailingBackslash = locator.Inspect(modsDir + Path.DirectorySeparatorChar);
        var trailingSlash = locator.Inspect(modsDir + "/");

        Check("L7 Mods path valid", plain.IsValid && string.Equals(plain.GamePath, gameDir, StringComparison.OrdinalIgnoreCase));
        Check("L7 Mods\\ trailing backslash valid", trailingBackslash.IsValid && string.Equals(trailingBackslash.GamePath, gameDir, StringComparison.OrdinalIgnoreCase), trailingBackslash.Error);
        Check("L7 Mods/ trailing slash valid", trailingSlash.IsValid && string.Equals(trailingSlash.GamePath, gameDir, StringComparison.OrdinalIgnoreCase), trailingSlash.Error);
    }

    private static async Task DeepSeek1_AutoInstallFlagPersistenceTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "ds1-auto")).FullName;
        var storePath = Path.Combine(dir, "queue.json");
        var store = new QueueStore(storePath);
        using var queue = new DownloadQueue(new ThrowingResolver(), store, new HttpClient(), dir)
        {
            Target = new DownloadTarget(Guid.NewGuid(), Path.Combine(dir, "Mods"), "p1", AutoInstall: false)
        };
        await queue.InitializeAsync();
        var manualJob = await queue.EnqueueAsync(new NexusDownloadRequest(2400, 1, "M", "M.zip", "1.0", NexusFileCategory.Main, 100, "zip"));
        Equal("DeepSeek#1 manual enqueue records AllowAutoInstall=false", false, manualJob.AllowAutoInstall);

        var reloaded = new QueueStore(storePath).Load().Single(j => j.Id == manualJob.Id);
        Equal("DeepSeek#1 AllowAutoInstall=false persists across reload", false, reloaded.AllowAutoInstall);

        queue.Target = new DownloadTarget(Guid.NewGuid(), Path.Combine(dir, "Mods"), "p1", AutoInstall: true);
        var autoJob = await queue.EnqueueAsync(new NexusDownloadRequest(2400, 2, "M", "M2.zip", "1.0", NexusFileCategory.Main, 100, "zip"));
        Equal("DeepSeek#1 re-enabled auto-install applies to new jobs only", true, autoJob.AllowAutoInstall);
        Equal("DeepSeek#1 earlier manual job stays AllowAutoInstall=false", false, queue.Jobs.Single(j => j.Id == manualJob.Id).AllowAutoInstall);
    }

    private static async Task DeepSeek3_MissingDownloadedFileRecoveryTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "ds3-missing")).FullName;
        var storePath = Path.Combine(dir, "queue.json");
        var existingZip = Path.Combine(dir, "present.zip");
        File.WriteAllText(existingZip, "zip");
        var missingZip = Path.Combine(dir, "gone.zip");

        var presentJob = NewJob(DownloadState.Downloaded) with { FilePath = existingZip };
        var missingJob = NewJob(DownloadState.Downloaded) with { FilePath = missingZip };
        var store = new QueueStore(storePath);
        store.Save([presentJob, missingJob]);

        using var queue = new DownloadQueue(new ThrowingResolver(), store, new HttpClient(), dir);
        await queue.InitializeAsync();

        var afterInitMissing = queue.Jobs.Single(j => j.Id == missingJob.Id);
        Check("DeepSeek#3 init turns missing Downloaded into retryable Failed",
            afterInitMissing.State == DownloadState.Failed && afterInitMissing.CanRetry && !afterInitMissing.CanInstall && afterInitMissing.FilePath is null,
            afterInitMissing.State.ToString());

        var afterInitPresent = queue.Jobs.Single(j => j.Id == presentJob.Id);
        Equal("DeepSeek#3 init keeps existing Downloaded intact", DownloadState.Downloaded, afterInitPresent.State);

        File.Delete(existingZip);
        queue.MarkFileMissing(presentJob.Id);
        var afterMarkMissing = queue.Jobs.Single(j => j.Id == presentJob.Id);
        Check("DeepSeek#3 MarkFileMissing transitions Downloaded to retryable Failed",
            afterMarkMissing.State == DownloadState.Failed && afterMarkMissing.CanRetry && !afterMarkMissing.CanInstall,
            afterMarkMissing.State.ToString());
    }

    private static void FileDescriptionHtmlCleanupTests()
    {
        var raw = "Line 1<br />Line 2<br>Line 3 &amp; &quot;quoted&quot;<br/><br/><br/>End";
        var cleaned = BbCodeParser.CleanInlineDescription(raw);
        Equal("file description cleans <br /> and HTML entities", "Line 1\nLine 2\nLine 3 & \"quoted\"\n\nEnd", cleaned);
    }

    private static void DisabledModSkipsDependencyIssuesTests()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "disabled-dep-skip")).FullName;
        var mods = Directory.CreateDirectory(Path.Combine(dir, "Mods")).FullName;
        var disabledCp = Directory.CreateDirectory(Path.Combine(mods, ".ContentPatcher")).FullName;
        File.WriteAllText(Path.Combine(disabledCp, "manifest.json"),
            """{"Name":"Content Patcher","UniqueID":"Pathoschild.ContentPatcher","Version":"2.7.2","EntryDll":"ContentPatcher.dll"}""");
        File.WriteAllText(Path.Combine(disabledCp, "ContentPatcher.dll"), "dll");

        var disabledPack = Directory.CreateDirectory(Path.Combine(mods, ".FurniturePack")).FullName;
        File.WriteAllText(Path.Combine(disabledPack, "manifest.json"),
            """{"Name":"Furniture Pack","UniqueID":"Test.Furniture","Version":"1.0.0","ContentPackFor":{"UniqueID":"Pathoschild.ContentPatcher"}}""");

        var scanner = new ModScanner();
        var enabler = new ModEnabler();
        var scanDisabled = scanner.Scan(mods);
        Equal("disabled content pack with disabled prerequisite reports 0 issues", 0, scanDisabled.IssueCount);

        var pack = scanDisabled.Mods.Single(m => m.UniqueId == "Test.Furniture");
        Check("enable content pack succeeds", enabler.TrySetEnabled(pack, true, out var err), err);
        var scanEnabled = scanner.RefreshSwitches(scanDisabled, [pack], enabled: true);
        var enabledPack = scanEnabled.Mods.Single(m => m.UniqueId == "Test.Furniture");
        Check("enabled content pack with disabled prerequisite reports MissingDependency",
            enabledPack.Issues.Any(i => i.Kind == ValleyLauncher.Core.Mods.ModIssueKind.MissingDependency) && scanEnabled.IssueCount == 1);

        Check("disable content pack again succeeds", enabler.TrySetEnabled(enabledPack, false, out var err2), err2);
        var scanDisabledAgain = scanner.RefreshSwitches(scanEnabled, [enabledPack], enabled: false);
        Equal("re-disabling content pack clears MissingDependency", 0, scanDisabledAgain.IssueCount);
    }

    private static async Task SmapiUpdaterTests()
    {
        Equal("SMAPI tag parser parses redirect URL", "4.5.2",
            SmapiUpdater.TryParseReleaseTagFromUrl(new Uri("https://github.com/Pathoschild/SMAPI/releases/tag/v4.5.2")));
        Check("SMAPI tag validator rejects path traversal", !SmapiUpdater.IsSafeVersionTag("../4.5.2") && !SmapiUpdater.IsSafeVersionTag("4.5.2/evil"));
        Equal("SMAPI installer zip URL matches official release asset",
            "https://github.com/Pathoschild/SMAPI/releases/download/4.5.2/SMAPI-4.5.2-installer.zip",
            SmapiUpdater.BuildInstallerZipUrl("4.5.2"));

        // 1) 302 redirect path + 2-minute cache avoids repeat requests
        var redirectCalls = 0;
        var updaterRedirect = new SmapiUpdater(
            new GameLocator(),
            Path.Combine(_root, "smapi-stage-1"),
            () => new FaultHandler((req, _) =>
            {
                redirectCalls++;
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://github.com/Pathoschild/SMAPI/releases/tag/4.5.2");
                return Task.FromResult(resp);
            }));
        var first = await updaterRedirect.CheckLatestAsync();
        var second = await updaterRedirect.CheckLatestAsync();
        Check("SMAPI CheckLatestAsync uses 302 redirect & caches result",
            first.Success && first.LatestVersion == "4.5.2" && second.Success && second.LatestVersion == "4.5.2" && redirectCalls == 1,
            $"calls={redirectCalls} ver={first.LatestVersion}");

        // 2) Fallback to GitHub REST API when redirect doesn't yield a tag
        var updaterFallback = new SmapiUpdater(
            new GameLocator(),
            Path.Combine(_root, "smapi-stage-2"),
            () => new FaultHandler((req, _) =>
            {
                if (req.RequestUri!.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"tag_name":"v4.6.0"}""", Encoding.UTF8, "application/json")
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }));
        var fb = await updaterFallback.CheckLatestAsync();
        Check("SMAPI CheckLatestAsync falls back to API when redirect fails", fb.Success && fb.LatestVersion == "4.6.0", fb.Error);

        // 3) Safe archive extraction + Windows installer discovery + Zip-Slip rejection
        var dir = Directory.CreateDirectory(Path.Combine(_root, "smapi-zip-test")).FullName;
        var validZip = Path.Combine(dir, "valid.zip");
        using (var z = ZipFile.Open(validZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("SMAPI 4.5.2 installer/internal/windows/SMAPI.Installer.exe").Open())) w.Write("exe");
            using (var w = new StreamWriter(z.CreateEntry("SMAPI 4.5.2 installer/internal/windows/SMAPI.Installer.dll").Open())) w.Write("dll");
        }
        var outDir = Path.Combine(dir, "out");
        SmapiUpdater.ExtractArchiveSafely(validZip, outDir);
        var found = SmapiUpdater.FindWindowsInstaller(outDir);
        Check("SMAPI FindWindowsInstaller locates exe & sets parent working dir",
            found is not null
            && found.Value.ExePath.EndsWith("SMAPI.Installer.exe", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(found.Value.WorkingDirectory), "SMAPI 4.5.2 installer", StringComparison.OrdinalIgnoreCase),
            found?.WorkingDirectory);

        var evilZip = Path.Combine(dir, "evil.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(z.CreateEntry("../escape.txt").Open());
            w.Write("bad");
        }
        var threw = false;
        try { SmapiUpdater.ExtractArchiveSafely(evilZip, Path.Combine(dir, "evil-out")); }
        catch (InvalidDataException) { threw = true; }
        Check("SMAPI ExtractArchiveSafely blocks Zip-Slip traversal", threw);

        // 4) Snapshot backup + automatic rollback restores previous SMAPI & leaves user mods untouched
        var selfTest = SmapiUpdater.RunRollbackSelfTest(Path.Combine(_root, "smapi-rollback-stage"));
        Check("SMAPI rollback self-test restores corrupted files and keeps user mods", selfTest.Passed, selfTest.Summary);

        // 5) Fresh-install failure cleanup removes residual StardewModdingAPI.* and smapi-internal without touching vanilla or user mods
        var freshDir = Directory.CreateDirectory(Path.Combine(_root, "smapi-fresh-rollback")).FullName;
        var freshGame = Directory.CreateDirectory(Path.Combine(freshDir, "game")).FullName;
        var freshUserMod = Directory.CreateDirectory(Path.Combine(freshGame, "Mods", "KeepMe")).FullName;
        File.WriteAllText(Path.Combine(freshGame, "Stardew Valley.exe"), "VANILLA");
        File.WriteAllText(Path.Combine(freshUserMod, "manifest.json"), "KEEP");
        var freshSnap = SmapiUpdater.CreateBackup(freshGame, Path.Combine(freshDir, "backup"), null);
        File.WriteAllText(Path.Combine(freshGame, "StardewModdingAPI.exe"), "HALF_WRITTEN");
        Directory.CreateDirectory(Path.Combine(freshGame, "smapi-internal"));
        File.WriteAllText(Path.Combine(freshGame, "smapi-internal", "broken.dat"), "BAD");
        var (freshRestored, freshNote) = SmapiUpdater.RestoreBackup(freshSnap, freshGame);
        Check("SMAPI fresh-install rollback cleans partial SMAPI files & keeps vanilla/user mods",
            freshRestored
            && !File.Exists(Path.Combine(freshGame, "StardewModdingAPI.exe"))
            && !Directory.Exists(Path.Combine(freshGame, "smapi-internal"))
            && File.Exists(Path.Combine(freshGame, "Stardew Valley.exe"))
            && File.ReadAllText(Path.Combine(freshUserMod, "manifest.json")) == "KEEP",
            freshNote);
    }

    private static void NexusCategoriesAndQueryTests()
    {
        Equal("NexusCategories has 6 logical groups", 6, NexusCategories.Groups.Count);
        Equal("NexusCategories has all 26 Stardew categories", 26, NexusCategories.All.Count);
        Equal("NexusCategories raw names are unique", 26,
            NexusCategories.All.Select(c => c.RawName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Equal("NexusCategories translates Modding Tools", "前置与工具", NexusCategories.Translate("Modding Tools"));
        Equal("NexusCategories translates Expansions", "扩展包", NexusCategories.Translate("Expansions"));
        Equal("NexusCategories translates Characters", "NPC", NexusCategories.Translate("Characters"));
        Equal("NexusCategories translates New Characters", "新增 NPC", NexusCategories.Translate("New Characters"));
        Equal("NexusCategories translates Player", "玩家外观", NexusCategories.Translate("Player"));
        Equal("NexusCategories translates User Interface", "界面", NexusCategories.Translate("User Interface"));
        Equal("NexusCategories translates Cheats", "辅助与作弊", NexusCategories.Translate("Cheats"));
        Equal("NexusCategories translates Livestock and Animals", "畜牧与动物", NexusCategories.Translate("Livestock and Animals"));
        Equal("NexusCategories translates Portraits", "立绘", NexusCategories.Translate("Portraits"));
        Equal("NexusCategories translates Crafting", "制作与加工", NexusCategories.Translate("Crafting"));
        Equal("NexusCategories translates Audio", "音乐与音效", NexusCategories.Translate("Audio"));
        Equal("NexusCategories translates Locations", "场景和地点", NexusCategories.Translate("Locations"));
        Equal("NexusCategories translates Miscellaneous", "其他", NexusCategories.Translate("Miscellaneous"));
        Equal("NexusCategories translates Pets / Horses", "宠物与马匹", NexusCategories.Translate("Pets / Horses"));
        Equal("NexusCategories translates case-insensitively", "家具", NexusCategories.Translate("furniture"));
        Equal("NexusCategories keeps unknown category name", "Future Category", NexusCategories.Translate("Future Category"));
        Equal("NexusCategories handles null/empty", string.Empty, NexusCategories.Translate("   "));
        Equal("NexusCategories exposes 5 sort options", 5, NexusCategories.SortOptions.Count);
        Equal("NexusCategories Trending label is 近期热门", "近期热门", NexusCategories.SortLabel(NexusModSort.Trending));
        Equal("NexusCategories Trending hint is 近 30 天", "近 30 天",
            NexusCategories.SortOptions.Single(o => o.Sort == NexusModSort.Trending).Hint);
        Check("NexusCategories excludes New Characters when filtering Characters",
            NexusCategories.GetExcludedSiblingCategories("Characters").SequenceEqual(["New Characters"]));
        Check("NexusCategories has no exclusions for New Characters",
            NexusCategories.GetExcludedSiblingCategories("New Characters").Count == 0);

        var fixedNow = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var expectedCutoff = fixedNow.AddDays(-30).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        // 1) Category browse sets facets.categoryName for non-overlapping categories
        var catVars = NexusGraphQlCatalog.BuildBrowseVariables(
            NexusModQuery.Browse(NexusModSort.Popular, 0, 24, "Furniture"), fixedNow);
        var catFacets = (Dictionary<string, object?>)catVars["facets"]!;
        Check("Category browse sets facets.categoryName",
            catFacets.TryGetValue("categoryName", out var catVal) && catVal is string[] arr && arr.SequenceEqual(["Furniture"]));
        Check("Category browse does not add filter when no search/trending", !catVars.ContainsKey("filter"));

        // 1b) Overlapping category ("Characters") uses filter.categoryName EQUALS + NOT_EQUALS "New Characters"
        var charVars = NexusGraphQlCatalog.BuildBrowseVariables(
            new NexusModQuery("sebastian", NexusModSort.Trending, 0, 24, null, "Characters"), fixedNow);
        var charFacets = (Dictionary<string, object?>)charVars["facets"]!;
        var charFilter = (Dictionary<string, object?>)charVars["filter"]!;
        var charRules = ((object[])charFilter["categoryName"]!).Cast<Dictionary<string, object?>>().ToList();
        Check("Characters browse omits facets.categoryName and excludes New Characters in filter",
            !charFacets.ContainsKey("categoryName")
            && charRules.Count == 2
            && charRules[0]["value"]?.ToString() == "Characters" && charRules[0]["op"]?.ToString() == "EQUALS"
            && charRules[1]["value"]?.ToString() == "New Characters" && charRules[1]["op"]?.ToString() == "NOT_EQUALS"
            && charFilter.ContainsKey("nameStemmed")
            && charFilter.ContainsKey("createdAt"));

        // 2) Trending adds 30-day createdAt filter and sorts by endorsements DESC
        var trendVars = NexusGraphQlCatalog.BuildBrowseVariables(
            NexusModQuery.Browse(NexusModSort.Trending, 0, 24), fixedNow);
        var trendFilter = (Dictionary<string, object?>)trendVars["filter"]!;
        var createdEntries = (object[])trendFilter["createdAt"]!;
        var createdRule = (Dictionary<string, object?>)createdEntries[0];
        Equal("Trending sets createdAt GT 30 days ago", expectedCutoff, createdRule["value"]?.ToString());
        Equal("Trending sets createdAt op GT", "GT", createdRule["op"]?.ToString());
        var trendSort = (Dictionary<string, object?>)((Dictionary<string, object?>[])trendVars["sort"]!)[0];
        Check("Trending sorts by endorsements DESC", trendSort.ContainsKey("endorsements"));

        // 3) Endorsed sorts by endorsements DESC without createdAt filter
        var endorsedVars = NexusGraphQlCatalog.BuildBrowseVariables(
            NexusModQuery.Browse(NexusModSort.Endorsed, 0, 24), fixedNow);
        Check("Endorsed does not add createdAt filter", !endorsedVars.ContainsKey("filter"));
        var endorsedSort = (Dictionary<string, object?>)((Dictionary<string, object?>[])endorsedVars["sort"]!)[0];
        Check("Endorsed sorts by endorsements DESC", endorsedSort.ContainsKey("endorsements"));

        // 4) Combined Search + Category + Trending includes all three
        var comboVars = NexusGraphQlCatalog.BuildBrowseVariables(
            new NexusModQuery("winter", NexusModSort.Trending, 0, 24, null, "Furniture"), fixedNow);
        var comboFacets = (Dictionary<string, object?>)comboVars["facets"]!;
        var comboFilter = (Dictionary<string, object?>)comboVars["filter"]!;
        Check("Combined query keeps categoryName + nameStemmed + createdAt",
            comboFacets.ContainsKey("categoryName")
            && comboFilter.ContainsKey("nameStemmed")
            && comboFilter.ContainsKey("createdAt"));

        // 5) ModId lookup ignores category and 30-day Trending window
        var modIdVars = NexusGraphQlCatalog.BuildBrowseVariables(
            new NexusModQuery(null, NexusModSort.Trending, 0, 24, 2400, "Furniture"), fixedNow);
        var modIdFacets = (Dictionary<string, object?>)modIdVars["facets"]!;
        var modIdFilter = (Dictionary<string, object?>)modIdVars["filter"]!;
        var modIdSort = (Dictionary<string, object?>)((Dictionary<string, object?>[])modIdVars["sort"]!)[0];
        Check("ModId lookup ignores categoryName facet", !modIdFacets.ContainsKey("categoryName"));
        Check("ModId lookup ignores createdAt window and filters by gameId+modId",
            !modIdFilter.ContainsKey("createdAt") && modIdFilter.ContainsKey("gameId") && modIdFilter.ContainsKey("modId"));
        Check("ModId lookup resets sort to downloads", modIdSort.ContainsKey("downloads"));
    }

    private static void NexusRequirementVersionParserAndUpdateKeyTests()
    {
        // UpdateKey parser handles bare, spaced, and @subkey forms
        Equal("UpdateKey parses Nexus:1915", 1915L, NexusUpdateKeyParser.TryParseNexusModId(["Nexus:1915"]) ?? 0L);
        Equal("UpdateKey parses spaced Nexus: 2400", 2400L, NexusUpdateKeyParser.TryParseNexusModId(["Nexus: 2400"]) ?? 0L);
        Equal("UpdateKey parses subkey Nexus:57030@Main", 57030L, NexusUpdateKeyParser.TryParseNexusModId(["Nexus:57030@Main"]) ?? 0L);
        Check("UpdateKey MatchesNexusModId matches subkey", NexusUpdateKeyParser.MatchesNexusModId(["Nexus:1915@Optional"], 1915));
        Check("UpdateKey ignores non-Nexus keys", NexusUpdateKeyParser.TryParseNexusModId(["GitHub:Pathoschild/SMAPI"]) is null);

        // Positive minimum version extraction (bare & explicit)
        Check("Parses bare version '4.0.6'",
            NexusRequirementVersionParser.TryExtractMinimumVersion("4.0.6", "SMAPI - Stardew Modding API", out var v1, out var b1)
            && v1.ToString() == "4.0.6" && b1);
        Check("Parses bare version 'v4.1.7+'",
            NexusRequirementVersionParser.TryExtractMinimumVersion("v4.1.7+", "SMAPI - Stardew Modding API", out var v2, out var b2)
            && v2.ToString() == "4.1.7" && b2);
        Check("Parses explicit 'Requires v2.0+'",
            NexusRequirementVersionParser.TryExtractMinimumVersion("Requires v2.0+", "Content Patcher", out var v3, out var b3)
            && v3.ToString() == "2.0.0" && b3);
        Check("Parses named prerequisite 'SMAPI 4.1.0 or higher'",
            NexusRequirementVersionParser.TryExtractMinimumVersion("SMAPI 4.1.0 or higher", "SMAPI - Stardew Modding API", out var v4, out var b4)
            && v4.ToString() == "4.1.0" && b4);
        Check("Parses phrase with context keeps ShowNotes (isBare=false)",
            NexusRequirementVersionParser.TryExtractMinimumVersion("Requires 1.16.0+ for new portraits", "Content Patcher", out var v5, out var b5)
            && v5.ToString() == "1.16.0" && !b5);
        Check("Parses Chinese '最低 2.3.1'",
            NexusRequirementVersionParser.TryExtractMinimumVersion("最低 2.3.1", "SpaceCore", out var v6, out var b6)
            && v6.ToString() == "2.3.1" && b6);
        Check("Parses 'Stardew Modding API is required (>= 3.6.1)' without game-version false reject",
            NexusRequirementVersionParser.TryExtractMinimumVersion("Stardew Modding API is required (>= 3.6.1)", "SMAPI - Stardew Modding API", out var v7, out _)
            && v7.ToString() == "3.6.1");
        Check("Parses plural 'Main Requirement (Requires versions 2.5.3 or above!)'",
            NexusRequirementVersionParser.TryExtractMinimumVersion("Main Requirement (Requires versions 2.5.3 or above!)", "Ridgeside Village", out var v8, out _)
            && v8.ToString() == "2.5.3");

        // Negative real-world Nexus trap cases (must NOT false-positive!)
        Check("Rejects 'Tested on version 4.0.4' and 'Tested with 2.0.2'",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("Tested on version 4.0.4", "SMAPI - Stardew Modding API", out _, out _)
            && !NexusRequirementVersionParser.TryExtractMinimumVersion("Tested with 2.0.2", "Content Patcher", out _, out _));
        Check("Rejects parent-mod version trap 'Required for FTM v1.16.0 or newer'",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("Required for FTM v1.16.0 or newer", "Content Patcher", out _, out _)
            && !NexusRequirementVersionParser.TryExtractMinimumVersion("Required for FTM v1.16.0 or newer", "Farm Type Manager (FTM)", out _, out _));
        Check("Rejects parent changelog trap '(> 1.24 has no other dependencies, older versions need PyTK)'",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("(> 1.24 has no other dependencies, older versions need PyTK)", "SMAPI - Stardew Modding API", out _, out _));
        Check("Rejects Portraiture changelog trap",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("(> 1.10.0 no other dependencies, older versions [1.61+] need PyTK)", "SMAPI - Stardew Modding API", out _, out _));
        Check("Rejects Stardew game version trap 'Required for Stardew Valley 1.6+'",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("Required for Stardew Valley 1.6+", "Content Patcher", out _, out _));
        Check("Rejects foreign object trap 'Version 1.6+ of the game'",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("Version 1.6+ of the game", "Content Patcher", out _, out _));
        Check("Rejects bare integer '2024'",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("2024", "Content Patcher", out _, out _));
        Check("Rejects non-version notes",
            !NexusRequirementVersionParser.TryExtractMinimumVersion("Framework Mod", "Content Patcher", out _, out _)
            && !NexusRequirementVersionParser.TryExtractMinimumVersion("Required", "SpaceCore", out _, out _)
            && !NexusRequirementVersionParser.TryExtractMinimumVersion("Optional", "GMCM", out _, out _));

        // Batch version query (modsByUid UID encoding + response parsing)
        string? capturedBody = null;
        using var batchHttp = new HttpClient(new FaultHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    { "data": { "modsByUid": { "nodes": [
                      { "modId": 1915, "version": "2.9.1" },
                      { "modId": 2400, "version": "4.5.2" },
                      { "modId": 0, "version": "" }
                    ] } } }
                    """, Encoding.UTF8, "application/json")
            };
        }));
        var batchCatalog = new NexusGraphQlCatalog(batchHttp, new NexusRequestThrottle());
        var batchMap = batchCatalog.GetLatestVersionsAsync([1915, 2400, 1915, 0]).GetAwaiter().GetResult();
        var expectedUid1915 = (((ulong)NexusConstants.GameId << 32) | 1915UL).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Check("GetLatestVersionsAsync sends encoded Nexus UID", capturedBody is not null && capturedBody.Contains(expectedUid1915));
        Equal("GetLatestVersionsAsync extracts valid entries", 2, batchMap.Count);
        Equal("GetLatestVersionsAsync maps #1915", "2.9.1", batchMap[1915]);
        Equal("GetLatestVersionsAsync maps #2400", "4.5.2", batchMap[2400]);
    }

    private sealed class FaultHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class SlowStreamHandler(TaskCompletionSource<bool> firstChunkRead, int totalBytes, int initialBytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new BlockingChunkStream(firstChunkRead, initialBytes))
            };
            response.Content.Headers.ContentLength = totalBytes;
            return Task.FromResult(response);
        }
    }

    private sealed class BlockingChunkStream(TaskCompletionSource<bool> firstChunkRead, int initialBytes) : Stream
    {
        private bool _sentFirst;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentFirst)
            {
                _sentFirst = true;
                var n = Math.Min(buffer.Length, initialBytes);
                buffer[..n].Span.Fill((byte)'A');
                firstChunkRead.TrySetResult(true);
                return n;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
