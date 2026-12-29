using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record Product(string Key, string Biz, string Id, string Title, string Folder, string Exe,
    string Release, string? PublishedDigest = null)
{
    internal string Channel { get; init; } = "cn";
    internal string? BiliLauncher => Key switch
    {
        "hk4e" => "umfgRO5gh5", "hkrpg" => "6P5gHMNyK3", "nap" => "xV0f4r1GT0", _ => null
    };
    internal bool MatchesBiz(string name) => name == Biz || Channel == "bili" && name == Key + "_bilibili";

    internal static readonly Product[] All =
    [
        new("hk4e", "hk4e_cn", "1Z8W5NHUQb", "原神", "Genshin Impact Game", "YuanShen.exe",
            "7.3.0", "7d3b0b48c058f853e92b984835f940b6"),
        new("hkrpg", "hkrpg_cn", "64kMb5iAWu", "崩坏：星穹铁道", "Star Rail Game", "StarRail.exe",
            "4.8.0", "f6a1c658e6ba2632dc6df10571827118"),
        new("nap", "nap_cn", "x6znKlJ0xK", "绝区零", "ZenlessZoneZero Game", "ZenlessZoneZero.exe",
            "3.4.0", "e2d45cfab62c25ed3a43bf31dc98d020"),
        new("hyg", "hyg_cn", "ERYDdvf0w8", "星布谷地", "PetitPlanet Game", "PetitPlanet.exe", "1.0.0"),
        new("bh3", "bh3_cn", "osvnlOc0S8", "崩坏3", "Honkai Impact 3rd Game", "BH3.exe", "9.2.0")
    ];

    internal static Product? Find(string key) => All.FirstOrDefault(p => p.Key == key);

    // The public HYP getGameConfigs, getGameBranches and getGameScanInfo feeds
    // are independent per launcher. The B feeds currently publish the same
    // binaries as CN, but must never acquire a future CN id or hash implicitly.
    private static readonly Product[] Bilibili =
    [
        Find("hk4e")! with { Channel = "bili", Id = "T2S0Gz4Dr2", Release = "7.3.0",
            PublishedDigest = "7d3b0b48c058f853e92b984835f940b6" },
        Find("hkrpg")! with { Channel = "bili", Id = "EdtUqXfCHh", Release = "4.8.0",
            PublishedDigest = "f6a1c658e6ba2632dc6df10571827118" },
        Find("nap")! with { Channel = "bili", Id = "HXAFlmYa17", Release = "3.4.0",
            PublishedDigest = "e2d45cfab62c25ed3a43bf31dc98d020" },
        Find("hyg")! with { Channel = "bili", Id = "", PublishedDigest = null },
        Find("bh3")! with { Channel = "bili", Id = "", PublishedDigest = null }
    ];

    private static readonly Product[] Overseas =
    [
        new("hk4e", "hk4e_global", "gopR6Cufr3", "Genshin Impact", "Genshin Impact game",
            "GenshinImpact.exe", "7.3.0", "e8610dfda8c4ee109b4bb07b7b546a5a") { Channel = "os" },
        new("hkrpg", "hkrpg_global", "4ziysqXOQ8", "Star Rail", "Star Rail Games",
            "StarRail.exe", "4.8.0", "40a22267cb827baf324020030602ea56") { Channel = "os" },
        new("nap", "nap_global", "U5hbdsT9W7", "ZenlessZoneZero", "ZenlessZoneZero Game",
            "ZenlessZoneZero.exe", "3.4.0", "766b68640ccffa1e275bfced82e65421") { Channel = "os" },
        new("hyg", "hyg_global", "viiywh5G2H", "PetitPlanet", "Petit Planet Game",
            "PetitPlanet.exe", "1.0.0") { Channel = "os" },
        // JP and Traditional Chinese actually share the same Unity app.info.
        // Their official game ids and executable hashes are distinct.
        new("bh3", "bh3_global", "5TIVvvcwtM", "Honkai Impact 3rd", "Honkai Impact 3rd game",
            "BH3.exe", "9.2.0", "c2ac52c00aa9f293debc3494d06b9d3f") { Channel = "os" },
        new("bh3", "bh3_global", "g0mMIvshDb", "崩壊3rd", "Houkai3rd game",
            "BH3.exe", "9.2.0", "005f7350ef8544b2b699208c11eb27c1") { Channel = "os" },
        new("bh3", "bh3_global", "uxB4MC7nzC", "붕괴3rd", "Honkai Impact 3rd kr game",
            "BH3.exe", "9.2.0", "1085a491906db1922f6bd956e7bf5016") { Channel = "os" },
        new("bh3", "bh3_global", "bxPTXSET5t", "Honkai Impact 3", "Honkai Impact 3 game",
            "BH3.exe", "9.2.0", "8f88a0c56929764f1f49f140fde5331e") { Channel = "os" },
        new("bh3", "bh3_global", "wkE5P5WsIf", "崩壊3rd", "Honkai Impact 3rd asia game",
            "BH3.exe", "9.2.0", "a3c400e7a473aedf2c2e8f87dc1963e4") { Channel = "os" }
    ];

    internal static IEnumerable<Product> Catalog => All.Concat(Bilibili).Concat(Overseas);
    private static readonly Dictionary<(string Key, string Channel), Product[]> Groups =
        Catalog.GroupBy(p => (p.Key, p.Channel)).ToDictionary(g => g.Key, g => g.ToArray());

    internal static Product[] Variants(Product game, string channel) =>
        Groups.TryGetValue((game.Key, channel), out var variants) ? [.. variants] : [];

    internal static bool Known(Product game) =>
        Groups.TryGetValue((game.Key, game.Channel), out var variants) && variants.Any(p => ReferenceEquals(p, game));

    internal static bool IsVersion(string? value)
        => value is not null && Regex.IsMatch(value, @"\A(0|[1-9][0-9]{0,2})(\.(0|[1-9][0-9]{0,2})){2}\z");
}

internal sealed record PublicBuild(string Version, string? Md5, string? Preload, bool Online)
{
    // Older retail executables may identify a game that needs an update.
    // They never authorize a launch or supply a digest for the current version.
    internal IReadOnlyDictionary<string,string>? Earlier { get; init; }
    internal bool Ambiguous { get; init; }
    internal string? Identify(string hash)
    {
        if (string.Equals(hash, Md5, StringComparison.OrdinalIgnoreCase)) return Version;
        return Earlier?.GetValueOrDefault(hash);
    }
    internal static PublicBuild Bundled(Product p) => new(p.Release, p.PublishedDigest, null, false);
}

internal interface IChannelCandidates
{
    IEnumerable<string> AvailableChannels(Product game);
}

internal sealed class ProductionCatalog
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 1024 * 1024
    };
    private const string International = "VYTpXlbWo8";
    internal sealed record Query(string Launcher, Product[] Games)
    {
        internal string Url(string method) =>
            (Launcher == International ? "https://sg-hyp-api.hoyoverse.com" : "https://hyp-api.mihoyo.com")
            + "/hyp/hyp-connect/api/" + method + "?launcher_id=" + Launcher
            + (Launcher == International ? "&language=en-us" : "&language=zh-cn")
            + string.Concat(Games.Select(p => "&game_ids%5B%5D=" + p.Id));
    }

    internal static List<Query> Queries(Func<Product, IEnumerable<string>>? available)
    {
        List<Query> queries = [new("jGHBHlcOq1", Product.All)];
        if (available == null) return queries;
        List<Product> overseas = [];
        foreach (var game in Product.All)
        {
            string[] channels;
            try { channels = available(game).ToArray(); }
            // Optional registrations can be stale, unreadable or malformed.
            // Keep the CN feed available without letting cancellation disappear.
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
                System.Security.SecurityException or InvalidOperationException or ArgumentException or
                NotSupportedException or System.ComponentModel.Win32Exception or JsonException or
                System.Security.Cryptography.CryptographicException or RegexMatchTimeoutException) { continue; }
            if (channels.Contains("os")) overseas.AddRange(Product.Variants(game, "os"));
            if (!channels.Contains("bili")) continue;
            string? launcher = game.BiliLauncher;
            if (launcher != null) queries.Add(new(launcher, Product.Variants(game, "bili")));
        }
        if (overseas.Count > 0) queries.Add(new(International, overseas.ToArray()));
        return queries;
    }

    private readonly Dictionary<Product, PublicBuild> current = Product.Catalog.ToDictionary(p => p, PublicBuild.Bundled);
    private readonly Dictionary<Product, DateTime> checkedAt = new();
    internal PublicBuild this[Product p] => current[p];

    internal async Task RefreshAsync(bool force, CancellationToken token, IChannelCandidates? channels = null)
    {
        token.ThrowIfCancellationRequested();
        var expiry = DateTime.UtcNow - TimeSpan.FromMinutes(10);
        var requests = channels == null ? Queries(null) :
            await Task.Run(() => Queries(channels.AvailableChannels), token).ConfigureAwait(false);
        var queries = requests
            .Where(q => force || q.Games.Any(p => checkedAt.GetValueOrDefault(p) < expiry));
        var responses = await Task.WhenAll(queries.Select(async query =>
        {
            var versions = ReadAsync(query.Url("getGameBranches"), token);
            var digests = ReadAsync(query.Url("getGameScanInfo"), token);
            await Task.WhenAll(versions, digests).ConfigureAwait(false);
            return (query.Games, Versions: await versions, Digests: await digests);
        })).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        foreach (var response in responses)
        {
            Apply(response.Versions, response.Digests, response.Games);
            foreach (var game in response.Games) checkedAt[game] = DateTime.UtcNow;
        }
    }

    private static async Task<string?> ReadAsync(string url, CancellationToken token)
    {
        try { return await Client.GetStringAsync(url, token).ConfigureAwait(false); }
        catch (HttpRequestException) { return null; }
        catch (IOException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    private static string? Field(JsonElement node, string key)
        => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement[] Rows(string? json, string key)
    {
        if (json == null) return [];
        try
        {
            using var data = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 30 });
            var root = data.RootElement;
            if (root.GetProperty("retcode").GetInt32() != 0) return [];
            return root.GetProperty("data").GetProperty(key).EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.Object).Select(x => x.Clone()).ToArray();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { return []; }
    }

    internal void Apply(string? versions, string? digests, Product[]? games = null)
    {
        var branches = Rows(versions, "game_branches");
        var scans = Rows(digests, "game_scan_info");
        foreach (var game in games ?? Product.All)
        {
            if (game.Id.Length == 0 || !Product.Known(game)) continue;
            var previous = current[game];
            current[game] = previous with { Online = false };
            var matches = branches.Where(row => row.TryGetProperty("game", out var app)
                && Field(app, "id") == game.Id && Field(app, "biz") == game.Biz).ToList();
            if (matches.Count != 1 || !matches[0].TryGetProperty("main", out var main)) continue;
            string? tag = Field(main, "tag");
            if (!Product.IsVersion(tag) || Version.Parse(tag!) < Version.Parse(previous.Version)) continue;
            string? preload = matches[0].TryGetProperty("pre_download", out var pre) ? Field(pre, "tag") : null;
            if (!Product.IsVersion(preload) || Version.Parse(preload!) <= Version.Parse(tag!)) preload = null;

            string? digest = previous.Version == tag ? previous.Md5 : null;
            var earlier = previous.Earlier;
            bool ambiguous = previous.Version == tag && previous.Ambiguous;
            var values = scans.Where(x => Field(x, "game_id") == game.Id).ToList();
            if (values.Count == 1 && values[0].TryGetProperty("game_exe_list", out var exes)
                && exes.ValueKind == JsonValueKind.Array)
            {
                var entries = exes.EnumerateArray().Select(e => (Version:Field(e,"version"), Hash:Field(e,"md5")))
                    .Where(e => Product.IsVersion(e.Version) && e.Hash != null && Regex.IsMatch(e.Hash, @"\A[0-9a-fA-F]{32}\z"))
                    .GroupBy(e => e.Version!).Select(g => (Version:g.Key, Hashes:g.Select(e => e.Hash!)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
                var hashes = entries.FirstOrDefault(e => e.Version == tag).Hashes;
                if (hashes != null)
                {
                    ambiguous = hashes.Length != 1 || entries.Any(e => e.Version != tag &&
                        e.Hashes.Contains(hashes[0], StringComparer.OrdinalIgnoreCase));
                    digest = ambiguous ? null : hashes[0];
                }
                earlier = entries.Where(e => e.Hashes.Length == 1 && Version.Parse(e.Version) < Version.Parse(tag!))
                    .GroupBy(e => e.Hashes[0], StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
                    .ToDictionary(g => g.Key, g => g.Single().Version, StringComparer.OrdinalIgnoreCase);
            }
            current[game] = new PublicBuild(tag!, digest, preload, true) { Earlier = earlier, Ambiguous = ambiguous };
        }
    }
}
