using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record Product(string Key, string Biz, string Id, string Title, string Folder, string Exe,
    string Release, string? PublishedDigest = null)
{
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
    private const string Endpoint = "https://hyp-api.mihoyo.com/hyp/hyp-connect/api/";
    private static readonly string Query = "?launcher_id=jGHBHlcOq1&language=zh-cn"
        + string.Concat(Product.All.Select(p => "&game_ids%5B%5D=" + p.Id));

    private readonly Dictionary<string, PublicBuild> current = Product.All.ToDictionary(p => p.Key, PublicBuild.Bundled);
    private DateTime checkedAt;
    internal PublicBuild this[Product p] => current[p.Key];

    internal async Task RefreshAsync(bool force, CancellationToken token)
    {
        if (!force && DateTime.UtcNow - checkedAt < TimeSpan.FromMinutes(10)) return;
        Task<string?> versions = ReadAsync("getGameBranches", token);
        Task<string?> digests = ReadAsync("getGameScanInfo", token);
        await Task.WhenAll(versions, digests).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Apply(await versions, await digests);
        checkedAt = DateTime.UtcNow;
    }

    private static async Task<string?> ReadAsync(string method, CancellationToken token)
    {
        try { return await Client.GetStringAsync(Endpoint + method + Query, token).ConfigureAwait(false); }
        catch (HttpRequestException) { return null; }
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

    internal void Apply(string? versions, string? digests)
    {
        var branches = Rows(versions, "game_branches");
        var scans = Rows(digests, "game_scan_info");
        foreach (var game in Product.All)
        {
            var previous = current[game.Key];
            current[game.Key] = previous with { Online = false };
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
            current[game.Key] = new PublicBuild(tag!, digest, preload, true) { Earlier = earlier, Ambiguous = ambiguous };
        }
    }
}
