using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Downloads;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Nexus;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.Tests;

internal static partial class Program
{
    private static int _passed;
    private static int _failed;
    private static string _root = string.Empty;

    private static async Task<int> Main(string[] args)
    {
        _root = Path.Combine(Path.GetTempPath(), "vl-phase2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        try
        {
            if (args.Contains("--mod-management-only", StringComparer.OrdinalIgnoreCase))
            {
                LauncherRegressionTests();
                await ReviewTests();
                SourceStoreTests();
                L5_UniquePathAvoidsDisabledPeerTests();
                DisabledModSkipsDependencyIssuesTests();
                NexusRequirementVersionParserAndUpdateKeyTests();
            }
            else if (args.Contains("--audit-only", StringComparer.OrdinalIgnoreCase))
            {
                await AuditFixTests();
            }
            else
            {
                NxmTests();
                InputTests();
                BbCodeTests();
                FileNameTests();
                LauncherRegressionTests();
                await ReviewTests();
                QueueStoreTests();
                await QueueRecoveryTests();
                CredentialTests();
                RegistryTests();
                SourceStoreTests();
                ErrorMappingTests();
                await CatalogTests();
                await RestClientTests();
                await DownloadResolverTests();
                await ImageCacheTests();
                await AuditFixTests();

                if (args.Contains("--live", StringComparer.OrdinalIgnoreCase))
                {
                    await LiveSmokeAsync();
                }
            }
        }
        finally
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch
            {
                // Temp files are best-effort.
            }
        }

        var sample = @"[img width=20,height=20]https://smapi.io/Content/images/pufferchick.svg[/img]
[size=5][b]Install SMAPI[/b][/size]
See the [url=https://stardewvalleywiki.com/Modding:Player_Guide]player's guide[/url]";
        var parsed = BbCodeParser.Parse(sample);
        var flattened = BlockText(parsed);
        Check("bbcode parameterised tag keeps content", flattened.Contains("Install SMAPI", StringComparison.Ordinal), flattened);
        Check("bbcode parameterised tag not leaked", !flattened.Contains("[size=", StringComparison.Ordinal) && !flattened.Contains("[url=", StringComparison.Ordinal), flattened);
        Check("bbcode parameterised image kept", parsed.OfType<BbcImageBlock>().Any(image => image.Url.Contains("pufferchick", StringComparison.Ordinal)));
        Check("bbcode trailing text after image not swallowed", flattened.Contains("player's guide", StringComparison.Ordinal), flattened);

        var s2 = @"[img width=1]u[/img]
[size=5][b]x[/b][/size]";
        var s2Text = BlockText(BbCodeParser.Parse(s2));
        Check("bbcode closing tag after malformed opening", s2Text.Contains('x') && !s2Text.Contains("[size=", StringComparison.Ordinal), s2Text);

        var s3 = @"[size=5][b]x[/b][/size]
See [url=https://e.example/a]g[/url]";
        Check("bbcode keeps link after size", BlockText(BbCodeParser.Parse(s3)).Contains("See g", StringComparison.Ordinal));

        Console.WriteLine();
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static string BlockText(IReadOnlyList<BbcBlock> blocks) => string.Join(" | ", blocks.Select(BlockText));

    private static string BlockText(BbcBlock block) => block switch
    {
        BbcParagraph paragraph => InlineText(paragraph.Inlines),
        BbcListBlock list => string.Join(" ", list.Items.Select(item => BlockText(item))),
        BbcQuoteBlock quote => BlockText(quote.Blocks),
        BbcSpoilerBlock spoiler => spoiler.Title + " " + BlockText(spoiler.Blocks),
        BbcCodeBlock code => code.Text,
        BbcImageBlock image => image.Url,
        _ => string.Empty
    };

    private static string InlineText(IReadOnlyList<BbcInline> inlines) => string.Concat(inlines.Select(InlineText));

    private static string InlineText(BbcInline inline) => inline switch
    {
        BbcText text => text.Text,
        BbcBold bold => InlineText(bold.Children),
        BbcItalic italic => InlineText(italic.Children),
        BbcUnderline underline => InlineText(underline.Children),
        BbcStrike strike => InlineText(strike.Children),
        BbcLink link => InlineText(link.Children),
        BbcLineBreak => " / ",
        _ => string.Empty
    };

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine("PASS  " + name);
        }
        else
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + (detail is null ? string.Empty : "  ::  " + detail));
        }
    }

    private static void Equal<T>(string name, T expected, T actual)
    {
        Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected={expected} actual={actual}");
    }

    private static void NxmTests()
    {
        const string valid = "nxm://stardewvalley/mods/54220/files/190501?key=abc123&expires=1893456000&user_id=42";
        Check("nxm valid parses", NxmLinkParser.TryParse(valid, out var link, out var error) && link is not null, error.ToString());
        Equal("nxm mod id", 54220L, link!.ModId);
        Equal("nxm file id", 190501L, link.FileId);
        Equal("nxm game", "stardewvalley", link.GameDomain);
        Equal("nxm key", "abc123", link.Key);
        Equal("nxm expiry", 1893456000L, link.Expires ?? 0);
        Equal("nxm user id", 42L, link.UserId ?? 0);
        Check("nxm has credentials", link.HasCredentials);
        Check("nxm not expired", !link.IsExpired(DateTimeOffset.UtcNow));

        Check("nxm quoted link parses", NxmLinkParser.TryParse("\"nxm://stardewvalley/mods/1/files/2\"", out _, out _));

        Check("nxm no credentials", NxmLinkParser.TryParse("nxm://stardewvalley/mods/1/files/2", out var bare, out _) && !bare!.HasCredentials);

        Check("nxm rejects empty", !NxmLinkParser.TryParse("", out _, out var emptyError) && emptyError == NxmParseError.Empty);
        Check("nxm rejects http", !NxmLinkParser.TryParse("https://www.nexusmods.com/stardewvalley/mods/1", out _, out var notNxm) && notNxm == NxmParseError.NotNxm);
        Check("nxm rejects other game", !NxmLinkParser.TryParse("nxm://skyrimspecialedition/mods/1/files/2", out _, out var otherGame) && otherGame == NxmParseError.UnsupportedGame);
        Check("nxm rejects collection", !NxmLinkParser.TryParse("nxm://stardewvalley/collections/abc/revisions/1", out _, out var unsupported) && unsupported == NxmParseError.UnsupportedLink);
        Check("nxm rejects missing file", !NxmLinkParser.TryParse("nxm://stardewvalley/mods/1", out _, out var missingFile)
            && missingFile is NxmParseError.MissingFileId or NxmParseError.UnsupportedLink);
        Check("nxm rejects zero id", !NxmLinkParser.TryParse("nxm://stardewvalley/mods/0/files/2", out _, out var badId) && badId == NxmParseError.InvalidId);

        Check("nxm expired ticket detected", NxmLinkParser.TryParse("nxm://stardewvalley/mods/1/files/2?key=k&expires=1700000000", out var expired, out _)
            && expired!.IsExpired(DateTimeOffset.UtcNow));
    }

    private static void InputTests()
    {
        Equal("input keyword", NexusInputKind.Keyword, NexusInputParser.Parse("automate").Kind);
        Equal("input keyword text", "automate", NexusInputParser.Parse("  automate  ").Keyword);
        Equal("input mod id", NexusInputKind.ModId, NexusInputParser.Parse("54220").Kind);
        Equal("input mod id value", 54220L, NexusInputParser.Parse("54220").ModId);

        var url = NexusInputParser.Parse("https://www.nexusmods.com/stardewvalley/mods/54220?tab=files");
        Check("input url", url.Kind == NexusInputKind.NexusUrl && url.ModId == 54220, url.Kind.ToString());

        var nxm = NexusInputParser.Parse("nxm://stardewvalley/mods/54220/files/190501?key=k&expires=1893456000");
        Check("input nxm", nxm.Kind == NexusInputKind.NxmLink && nxm.ModId == 54220, nxm.Kind.ToString());

        Equal("input empty", NexusInputKind.Empty, NexusInputParser.Parse("   ").Kind);
        Equal("input invalid url", NexusInputKind.Invalid, NexusInputParser.Parse("https://example.com/stardewvalley/mods/1").Kind);
        Equal("input invalid other game url", NexusInputKind.Invalid, NexusInputParser.Parse("https://www.nexusmods.com/skyrimspecialedition/mods/1").Kind);

        var filePage = NexusConstants.ModFilesPage(1401, 160476);
        Check("files page asks for mod manager", filePage.EndsWith("&nmm=1", StringComparison.Ordinal), filePage);
        Check("files page without file asks for mod manager",
            NexusConstants.ModFilesPage(1401).EndsWith("?tab=files&nmm=1", StringComparison.Ordinal));
    }

    private static void BbCodeTests()
    {
        var blocks = BbCodeParser.Parse("[b]hello[/b]\n<img src=x onerror=alert(1)>[list][*]one[/*][*]two[/*][/list]");
        Check("bbcode produces blocks", blocks.Count > 0);
        Check("bbcode bold text", blocks.OfType<BbcParagraph>().SelectMany(p => p.Inlines).OfType<BbcBold>().Any());
        Check("bbcode list", blocks.OfType<BbcListBlock>().Any(list => list.Items.Count == 2));

        Check("bbcode safe url http", BbCodeParser.IsSafeUrl("http://example.com/a.png", out _));
        Check("bbcode safe url https", BbCodeParser.IsSafeUrl("https://staticdelivery.nexusmods.com/a.png", out _));
        Check("bbcode rejects javascript", !BbCodeParser.IsSafeUrl("javascript:alert(1)", out _));
        Check("bbcode rejects file", !BbCodeParser.IsSafeUrl("file:///C:/Windows/notepad.exe", out _));

        var unsafeBlocks = BbCodeParser.Parse("[img]javascript:alert(1)[/img][url=file:///C:/x.txt]click[/url]");
        Check("bbcode drops unsafe image", !unsafeBlocks.OfType<BbcImageBlock>().Any(block => block.Url.StartsWith("javascript", StringComparison.OrdinalIgnoreCase)));
        Check("bbcode tolerates malformed", BbCodeParser.Parse("[b][list][*]no closers").Count >= 0);
        Check("bbcode tolerates empty", BbCodeParser.Parse(null).Count == 0);

        var script = BbCodeParser.Parse("<script>alert(1)</script>");
        Check("bbcode strips script tag", script.All(block => block is not BbcParagraph paragraph
            || paragraph.Inlines.OfType<BbcText>().All(text => !text.Text.Contains('<'))));

        // N1: 6000 层未闭合内联与块标签不得栈溢出且保留正文。
        var deepInline = BbCodeParser.Parse(string.Concat(Enumerable.Repeat("[b]", 6000)) + "deep-ok");
        Check("bbcode deep inline does not overflow", BlockText(deepInline).Contains("deep-ok", StringComparison.Ordinal));
        var deepQuote = BbCodeParser.Parse(string.Concat(Enumerable.Repeat("[quote]", 6000)) + "quote-ok");
        Check("bbcode deep block does not overflow", BlockText(deepQuote).Contains("quote-ok", StringComparison.Ordinal));

        // UI-01: 嵌套或未闭合 [url] 不得产出嵌套 BbcLink。
        static bool HasNestedLink(IEnumerable<BbcInline> inlines, bool insideLink = false)
        {
            foreach (var inline in inlines)
            {
                switch (inline)
                {
                    case BbcLink link:
                        if (insideLink || HasNestedLink(link.Children, true)) return true;
                        break;
                    case BbcBold bold when HasNestedLink(bold.Children, insideLink):
                    case BbcItalic italic when HasNestedLink(italic.Children, insideLink):
                    case BbcUnderline underline when HasNestedLink(underline.Children, insideLink):
                    case BbcStrike strike when HasNestedLink(strike.Children, insideLink):
                        return true;
                }
            }
            return false;
        }

        var unclosedNestedUrl = BbCodeParser.Parse("[url=https://a.example]see [url=https://b.example]here[/url]");
        var explicitNestedUrl = BbCodeParser.Parse("[url=https://a.example][b][url=https://b.example]inner[/url][/b][/url]");
        Check("bbcode flattens unclosed nested url",
            !unclosedNestedUrl.OfType<BbcParagraph>().Any(p => HasNestedLink(p.Inlines))
            && BlockText(unclosedNestedUrl).Contains("here", StringComparison.Ordinal));
        Check("bbcode flattens explicit nested url",
            !explicitNestedUrl.OfType<BbcParagraph>().Any(p => HasNestedLink(p.Inlines))
            && BlockText(explicitNestedUrl).Contains("inner", StringComparison.Ordinal));
    }

    private static void FileNameTests()
    {
        var name = DownloadFileName.BuildFileName("../../evil name?.zip", "zip", new Uri("https://example.com/x"));
        Check("filename strips traversal", !name.Contains("..") && !name.Contains('/') && !name.Contains('\\'), name);
        Check("filename keeps extension", name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase), name);

        var reserved = DownloadFileName.BuildFileName("CON", null, new Uri("https://example.com/file.zip"));
        Check("filename escapes device name", !reserved.Equals("CON", StringComparison.OrdinalIgnoreCase), reserved);

        var fallback = DownloadFileName.BuildFileName(null, null, new Uri("https://example.com/download"));
        Check("filename fallback not empty", fallback.Length > 0, fallback);

        var directory = Path.Combine(_root, "unique");
        Directory.CreateDirectory(directory);
        var first = DownloadFileName.UniquePath(directory, "mod.zip");
        File.WriteAllText(first, "x");
        var second = DownloadFileName.UniquePath(directory, "mod.zip");
        Check("unique path differs", !first.Equals(second, StringComparison.OrdinalIgnoreCase), second);
    }

    private static void QueueStoreTests()
    {
        var path = Path.Combine(_root, "queue-store", "downloads-queue.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var store = new QueueStore(path);
        var job = NewJob(DownloadState.Downloading);

        Check("queue save", store.Save([job]));
        var loaded = store.Load();
        Equal("queue load count", 1, loaded.Count);
        Equal("queue load id", job.Id, loaded[0].Id);
        Equal("queue load state", DownloadState.Downloading, loaded[0].State);
        Equal("queue load name", job.FileName, loaded[0].FileName);

        File.WriteAllText(path, "{ this is not json");
        var corrupt = new QueueStore(path);
        Equal("queue corrupt empty", 0, corrupt.Load().Count);
        Check("queue corrupt error set", !string.IsNullOrWhiteSpace(corrupt.LastError));
    }

    private static async Task QueueRecoveryTests()
    {
        var path = Path.Combine(_root, "queue-recovery", "downloads-queue.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var store = new QueueStore(path);
        var downloadedJob = NewJob(DownloadState.Downloaded);
        Directory.CreateDirectory(Path.GetDirectoryName(downloadedJob.FilePath!)!);
        File.WriteAllText(downloadedJob.FilePath!, "zip");
        store.Save([NewJob(DownloadState.Downloading), downloadedJob]);

        var directory = Path.Combine(_root, "queue-downloads");
        Directory.CreateDirectory(directory);
        using var queue = new DownloadQueue(new ThrowingResolver(), store, new HttpClient(), directory);
        await queue.InitializeAsync();

        var jobs = queue.Jobs;
        Equal("queue recovery keeps two", 2, jobs.Count);
        var interrupted = jobs.Single(job => job.State == DownloadState.Failed && job.Id != jobs[1].Id || job.State == DownloadState.Failed);
        Check("queue recovery fails interrupted", jobs.Any(job => job.State == DownloadState.Failed && (job.Error ?? string.Empty).Contains("上次会话中断")));
        Check("queue recovery keeps downloaded", jobs.Any(job => job.State == DownloadState.Downloaded));
        Check("queue recovery no active", !jobs.Any(job => job.IsActive));
        _ = interrupted;

        var reload = new QueueStore(path).Load();
        Check("queue recovery persists", reload.Any(job => job.State == DownloadState.Failed));
    }

    private static void CredentialTests()
    {
        if (!OperatingSystem.IsWindows())
        {
            Check("dpapi skipped on non-windows", true);
            return;
        }

        var path = Path.Combine(_root, "credentials", "credentials.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var store = new DpapiSecretStore(path);
        Check("dpapi starts empty", !store.Exists);

        var credentials = new NexusCredentials("secret-api-key-123", 7, "Tester", true, DateTimeOffset.UtcNow);
        Check("dpapi save", store.Save(credentials));
        var loaded = store.Load();
        Check("dpapi roundtrip", loaded is not null && loaded.ApiKey == credentials.ApiKey && loaded.UserName == "Tester" && loaded.IsPremium);

        var bytes = File.ReadAllBytes(path);
        Check("dpapi not plaintext", !Encoding.UTF8.GetString(bytes).Contains("secret-api-key-123"));
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        Check("dpapi tamper rejected", store.Load() is null);

        store.Delete();
        Check("dpapi delete", !store.Exists);
    }

    private static void RegistryTests()
    {
        if (!OperatingSystem.IsWindows())
        {
            Check("registry skipped on non-windows", true);
            return;
        }

        var root = "Software\\ValleyLauncherTests-" + Guid.NewGuid().ToString("N");
        var registry = new NxmProtocolRegistry(root);
        var exeA = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var exeB = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        var before = registry.GetStatus(exeA);
        Check("registry starts unregistered", !before.KeyExists && !before.RegisteredToSelf);

        var enabled = registry.Enable(exeA);
        Check("registry enable works", enabled.Success, enabled.Message);
        Check("registry self after enable", registry.GetStatus(exeA).RegisteredToSelf);

        var second = registry.Enable(exeB);
        Check("registry keeps previous handler", second.Success && (second.PreviousCommand ?? string.Empty).Contains("notepad", StringComparison.OrdinalIgnoreCase), second.PreviousCommand);
        Check("registry self after replace", registry.GetStatus(exeB).RegisteredToSelf);

        var restore = registry.Disable(second.PreviousCommand, exeB);
        Check("registry restore previous", restore.Success, restore.Message);
        Check("registry previous active", registry.GetStatus(exeA).RegisteredToSelf);

        var remove = registry.Disable(null, exeA);
        Check("registry remove own key", remove.Success && !registry.GetStatus(exeA).KeyExists, remove.Message);

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, false);
        }
        catch
        {
            // Already gone.
        }
    }

    private static void SourceStoreTests()
    {
        var path = Path.Combine(_root, "sources", "mod-sources.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var store = new ModSourceStore(path);

        store.Record(
        [
            new ModSourceRecord("Pathoschild.SMAPI", NexusConstants.GameDomain, 2400, 190501, "SMAPI.zip", "4.5.2", "SMAPI", DateTimeOffset.UtcNow),
            new ModSourceRecord("Pathoschild.ContentPatcher", NexusConstants.GameDomain, 1915, 190777, "CP.zip", "2.5.0", "ContentPatcher", DateTimeOffset.UtcNow)
        ]);

        Equal("sources count", 2, store.Load().Count);
        Check("sources find", store.Find("Pathoschild.SMAPI") is not null);

        store.Record([new ModSourceRecord("Pathoschild.SMAPI", NexusConstants.GameDomain, 2400, 190502, "SMAPI.zip", "4.5.3", "SMAPI", DateTimeOffset.UtcNow)]);
        var updated = store.Load();
        Equal("sources replaced", 2, updated.Count);
        Equal("sources newest wins", "4.5.3", updated.Single(record => record.UniqueId == "Pathoschild.SMAPI").FileVersion);

        File.WriteAllText(path, "not json");
        Equal("sources corrupt tolerant", 0, new ModSourceStore(path).Load().Count);
    }

    private static void ErrorMappingTests()
    {
        Equal("401 mapping", NexusErrorKind.Unauthorized, NexusException.FromStatus(401, null).Kind);
        Equal("403 mapping", NexusErrorKind.Forbidden, NexusException.FromStatus(403, null).Kind);
        Equal("404 mapping", NexusErrorKind.NotFound, NexusException.FromStatus(404, null).Kind);
        Equal("410 mapping", NexusErrorKind.Gone, NexusException.FromStatus(410, null).Kind);
        Equal("429 mapping", NexusErrorKind.RateLimited, NexusException.FromStatus(429, null, TimeSpan.FromSeconds(20)).Kind);
        Equal("5xx mapping", NexusErrorKind.ServerError, NexusException.FromStatus(503, null).Kind);
        Check("429 retryable", NexusException.FromStatus(429, null).IsRetryable);
        Check("404 not retryable", !NexusException.FromStatus(404, null).IsRetryable);
    }

    private static async Task CatalogTests()
    {
        var browseJson = """
            {"data":{"mods":{"totalCount":2,"nodes":[
              {"modId":2400,"name":"SMAPI","author":"Pathoschild","summary":"API","version":"4.5.2","createdAt":"2026-01-01T00:00:00Z","updatedAt":"2026-02-01T00:00:00Z","downloads":1200,"endorsements":99,"category":"Tools","thumbnailUrl":"https://staticdelivery.nexusmods.com/a.png","pictureUrl":"https://staticdelivery.nexusmods.com/b.png","adultContent":false},
              {"modId":1915,"name":"Content Patcher","author":"Pathoschild","summary":"Framework","version":"2.5.0","createdAt":"2026-01-01T00:00:00Z","updatedAt":"2026-02-02T00:00:00Z","downloads":900,"endorsements":50,"category":"Frameworks","thumbnailUrl":null,"pictureUrl":null,"adultContent":false}
            ]}}}
            """;

        var handler = new StubHandler((request, body) => JsonResponse(browseJson));
        using var http = new HttpClient(handler);
        var catalog = new NexusGraphQlCatalog(http, new NexusRequestThrottle(TimeSpan.Zero));

        var page = await catalog.GetModsAsync(NexusModQuery.Browse(NexusModSort.Popular, 0, 24));
        Equal("catalog total", 2, page.TotalCount);
        Equal("catalog items", 2, page.Items.Count);
        Equal("catalog first name", "SMAPI", page.Items[0].Name);
        Equal("catalog thumbnail fallback", "https://staticdelivery.nexusmods.com/a.png", page.Items[0].ThumbnailUrl);

        var browseRequest = handler.Requests.Last();
        Check("catalog browse sends domain", browseRequest.Body.Contains("stardewvalley"), browseRequest.Body);
        Check("catalog browse sends sort", browseRequest.Body.Contains("downloads"), browseRequest.Body);

        await catalog.GetModsAsync(new NexusModQuery("automate", NexusModSort.Newest, 0, 10));
        var searchRequest = handler.Requests.Last();
        Check("catalog search sends nameStemmed", searchRequest.Body.Contains("nameStemmed") && searchRequest.Body.Contains("automate"), searchRequest.Body);
        Check("catalog search sends sort", searchRequest.Body.Contains("createdAt"), searchRequest.Body);

        // 尾号查询走列表筛选项：filter.modId EQUALS，不走 nameStemmed。
        await catalog.GetModsAsync(NexusModQuery.ById(54220, NexusModSort.Popular, 0, 24));
        var idRequest = handler.Requests.Last();
        Check("catalog mod id filter", idRequest.Body.Contains("\"modId\"") && idRequest.Body.Contains("54220") && idRequest.Body.Contains("EQUALS"), idRequest.Body);
        Check("catalog mod id sends gameId", idRequest.Body.Contains("\"gameId\"") && idRequest.Body.Contains("1303"), idRequest.Body);
        Check("catalog mod id not keyword", !idRequest.Body.Contains("nameStemmed"), idRequest.Body);

        var limited = new NexusGraphQlCatalog(
            new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.TooManyRequests))),
            new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await limited.GetModsAsync(NexusModQuery.Browse(NexusModSort.Popular, 0, 10));
            Check("catalog 429 throws", false);
        }
        catch (NexusException ex)
        {
            Equal("catalog 429 kind", NexusErrorKind.RateLimited, ex.Kind);
        }

        // 模组不存在时 Nexus 返回 GraphQL error（extensions.code = NOT_FOUND），
        // 必须映射成 NotFound，而不是「无法解析的数据」。
        var missing = new NexusGraphQlCatalog(
            new HttpClient(new StubHandler((_, _) => JsonResponse(
                """{"errors":[{"message":"Mod not found","extensions":{"code":"NOT_FOUND"}}],"data":null}"""))),
            new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await missing.GetModAsync(190501);
            Check("catalog NOT_FOUND throws", false);
        }
        catch (NexusException ex)
        {
            Equal("catalog NOT_FOUND kind", NexusErrorKind.NotFound, ex.Kind);
        }
    }

    private static async Task RestClientTests()
    {
        var handler = new StubHandler((request, body) =>
        {
            var response = JsonResponse("""{"user_id":7,"name":"Tester","is_premium":true}""");
            response.Headers.Add("x-rl-hourly-remaining", "1900");
            response.Headers.Add("x-rl-daily-remaining", "19000");
            return response;
        });
        using var http = new HttpClient(handler);
        var rest = new NexusRestClient(http, new NexusRequestThrottle(TimeSpan.Zero));

        var validation = await rest.ValidateAsync("secret-key", CancellationToken.None);
        Equal("rest user id", 7L, validation.User.UserId);
        Equal("rest premium", true, validation.User.IsPremium);
        Equal("rest hourly limit", 1900, validation.RateLimit.HourlyRemaining ?? -1);
        Check("rest sends apikey header", handler.Requests.Last().Headers.ContainsKey("apikey"));

        var forbidden = new NexusRestClient(
            new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden))),
            new NexusRequestThrottle(TimeSpan.Zero));
        try
        {
            await forbidden.GetDownloadLinksAsync("k", 1, 2, null, null, CancellationToken.None);
            Check("rest 403 throws", false);
        }
        catch (NexusException ex)
        {
            Equal("rest 403 kind", NexusErrorKind.Forbidden, ex.Kind);
        }
    }

    private static async Task DownloadResolverTests()
    {
        var listJson = """[{"name":"CDN","short_name":"CDN","URI":"https://files.example.com/SMAPI.zip"}]""";

        var credentialPath = Path.Combine(_root, "resolver", "credentials.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(credentialPath)!);
        var credentialStore = new DpapiSecretStore(credentialPath);
        var rest = new NexusRestClient(new HttpClient(new StubHandler((_, _) => JsonResponse(listJson))), new NexusRequestThrottle(TimeSpan.Zero));
        var connection = new NexusConnectionService(credentialStore, rest);
        await connection.InitializeAsync();
        var resolver = new DownloadResolver(connection, rest);

        var request = new NexusDownloadRequest(2400, 190501, "SMAPI", "SMAPI.zip", "4.5.2", NexusFileCategory.Main, 1000);

        var notConnected = await resolver.ResolveAsync(request);
        Equal("resolver needs connection", DownloadOfferKind.NeedConnection, notConnected.Kind);

        if (OperatingSystem.IsWindows())
        {
            credentialStore.Save(new NexusCredentials("free-key", 7, "FreeUser", false, DateTimeOffset.UtcNow));
            await connection.InitializeAsync();
            Equal("resolver free connected", NexusConnectionState.Connected, connection.State);

            var free = await resolver.ResolveAsync(request);
            Equal("resolver free goes to website", DownloadOfferKind.Website, free.Kind);

            var expiredTicket = request with { NxmKey = "k", NxmExpires = 1700000000 };
            var expired = await resolver.ResolveAsync(expiredTicket);
            Equal("resolver free expired ticket", DownloadOfferKind.Expired, expired.Kind);

            credentialStore.Save(new NexusCredentials("premium-key", 7, "PremiumUser", true, DateTimeOffset.UtcNow));
            await connection.InitializeAsync();
            var premium = await resolver.ResolveAsync(request);
            Equal("resolver premium direct", DownloadOfferKind.Direct, premium.Kind);
            Check("resolver premium uri", premium.DirectUri?.AbsoluteUri.EndsWith("SMAPI.zip", StringComparison.Ordinal) == true);
        }
        else
        {
            Check("resolver capability skipped on non-windows", true);
        }
    }

    private static async Task ImageCacheTests()
    {
        var cacheDirectory = Path.Combine(_root, "images");
        Directory.CreateDirectory(cacheDirectory);
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) });
        using var http = new HttpClient(handler);
        var cache = new HttpImageCache(http, cacheDirectory, memoryLimit: 4);

        var bytes = await cache.GetAsync("https://staticdelivery.nexusmods.com/thumb.png");
        Check("image cache returns bytes", bytes is { Length: 4 });
        Check("image cache sends no apikey", !handler.Requests.Last().Headers.ContainsKey("apikey"));

        var cached = await cache.GetAsync("https://staticdelivery.nexusmods.com/thumb.png");
        Check("image cache hit", cached is { Length: 4 });
        Equal("image cache single request", 1, handler.Requests.Count);

        var missing = new HttpImageCache(
            new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound))),
            cacheDirectory);
        Check("image cache 404 null", await missing.GetAsync("https://staticdelivery.nexusmods.com/missing.png") is null);
    }

    private static async Task LiveSmokeAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- live Nexus GraphQL smoke test (anonymous) --");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            var catalog = new NexusGraphQlCatalog(http, new NexusRequestThrottle(TimeSpan.FromMilliseconds(1500)));

            var browse = await catalog.GetModsAsync(NexusModQuery.Browse(NexusModSort.Popular, 0, 3));
            Check("live browse returns mods", browse.Items.Count > 0 && browse.TotalCount > 1000, $"count={browse.Items.Count} total={browse.TotalCount}");
            Check("live browse first has name", !string.IsNullOrWhiteSpace(browse.Items.FirstOrDefault()?.Name));

            var search = await catalog.GetModsAsync(new NexusModQuery("automate", NexusModSort.Relevance, 0, 5));
            Check("live search returns matches", search.Items.Count > 0, $"count={search.Items.Count} total={search.TotalCount}");

            var detail = await catalog.GetModAsync(2400);
            Check("live detail has files", detail.Files.Count > 0, $"files={detail.Files.Count}");
            Check("live detail has main file", detail.Files.Any(file => file.Category is NexusFileCategory.Main or NexusFileCategory.Update));
            Console.WriteLine($"     live detail: {detail.Name} v{detail.Version}, files={detail.Files.Count}, requirements={(detail.Requirements.Known ? detail.Requirements.Mods.Count.ToString() : "unknown")}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("SKIP  live smoke test could not run: " + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static DownloadJob NewJob(DownloadState state) => new(
        Guid.NewGuid(),
        2400,
        190501,
        "SMAPI",
        "SMAPI.zip",
        "4.5.2",
        NexusFileCategory.Main,
        1000,
        100,
        state,
        Path.Combine(_root, "files", "SMAPI.zip"),
        null,
        "https://www.nexusmods.com/stardewvalley/mods/2400?tab=files&file_id=190501",
        DateTimeOffset.UtcNow,
        state == DownloadState.Downloaded ? DateTimeOffset.UtcNow : null,
        "zip");

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class ThrowingResolver : IDownloadResolver
    {
        public Task<DownloadOffer> ResolveAsync(NexusDownloadRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("resolver must not run during recovery");
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(pair => pair.Key, pair => string.Join(",", pair.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add(new CapturedRequest(request.Method.Method, request.RequestUri?.ToString() ?? string.Empty, headers, body));
            return _responder(request, body);
        }
    }

    private sealed record CapturedRequest(string Method, string Uri, Dictionary<string, string> Headers, string Body);
}
