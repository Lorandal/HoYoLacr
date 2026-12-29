using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Lacr;

// Only the base game's installation can vary. Account, history and other
// official services continue to use the five mainland Product.All entries.
internal sealed partial class RegisteredInstallations
{
    private static readonly string[] BiliRoots =
        [@"Software\miHoYo\HYP\standalone\14_0", @"Software\miHoYo\HYP\14_0"];
    private static readonly string[] GlobalRoots =
        [@"Software\Cognosphere\HYP\1_0", @"Software\Cognosphere\HYP\1_1",
         @"Software\Cognosphere\HYP\standalone\1_0"];

    // Ignore a stale or empty key without dropping other games or regions.
    // Do not recurse into arbitrary registry nodes, drives or account settings.
    internal static HypBinding? ChannelBinding(Product variant, string key, string biz, string id, string path)
    {
        if (!Product.Known(variant) || variant.Channel == "cn" || path.Length == 0) return null;
        bool Matches(string name) => variant.MatchesBiz(name);
        if (biz.Length != 0 && !Matches(biz)) return null;
        if (!Matches(key) && !(variant.Id.Length > 0 && key == variant.Id) &&
            !(Matches(biz) && (key.Length == 0 || variant.Channel == "bili" && key == variant.BiliLauncher ||
                key.StartsWith(variant.Biz + "_", StringComparison.Ordinal)))) return null;
        if (id.Length > 0 && (id.Length != 10 || !id.All(char.IsAsciiLetterOrDigit))) return null;
        if (id.Length > 0 && variant.Id.Length > 0 && id != variant.Id) return null;
        if (id.Length > 0 && variant.Id.Length == 0 && Product.Catalog.Any(g => g.Id == id)) return null;
        var binding = new HypBinding(variant.Biz, path) { Id = id };
        return binding.DirectoryFor(variant) == null ? null : binding;
    }

    private static IEnumerable<HypBinding> BindingsUnder(Product variant, string folder)
    {
        using var root = Registry.CurrentUser.OpenSubKey(folder, writable: false);
        if (root == null) yield break;
        HypBinding? Read(RegistryKey entry, string name) =>
            ChannelBinding(variant, name, ReadValue(entry, "GameBiz"), ReadValue(entry, "GameId"), ReadValue(entry, "GameInstallPath"));
        if (Read(root, "") is { } direct) yield return direct;
        foreach (var name in root.GetSubKeyNames().Order(StringComparer.Ordinal).Take(128))
        {
            if (!name.StartsWith(variant.Key + "_", StringComparison.Ordinal) && name != variant.Id) continue;
            HypBinding? binding;
            try
            {
                using var entry = root.OpenSubKey(name, writable: false);
                if (entry == null) continue;
                binding = Read(entry, name);
            }
            catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { continue; }
            if (binding != null) yield return binding;
        }
        if (StandardChannelFolder(variant, ReadValue(root, "InstallPath")) is { } fallback)
            yield return fallback;
    }

    private static HypBinding? StandardChannelFolder(Product variant, string directory)
    {
        if (InstallPolicy.GameFolder(directory, variant) is not string launcher) return null;
        string path = Path.Join(launcher, "games", variant.Folder);
        if (InstallPolicy.GameFolder(path, variant) == null || !OrdinaryFolder(path) ||
            !File.Exists(Path.Join(path, variant.Exe))) return null;
        // A launcher root supplies a candidate only, not a binding.
        return new("", path);
    }

    private IEnumerable<HypBinding> AlternateBindings(Product variant)
    {
        if (readBinding != null)
        {
            var supplied = readBinding(variant);
            if (supplied.Biz == variant.Biz && supplied.DirectoryFor(variant) != null) yield return supplied;
            yield break;
        }
        var roots = variant.Channel == "bili" ? BiliRoots : GlobalRoots;
        foreach (string root in roots)
        {
            var candidates = new List<HypBinding>();
            try { candidates.AddRange(BindingsUnder(variant, root)); }
            catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
            if (variant.Channel == "bili" && variant.BiliLauncher is { } launcher)
            {
                try { candidates.AddRange(BindingsUnder(variant, root + "\\" + launcher)); }
                catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
            }
            foreach (var item in candidates) yield return item;
        }
        if (variant.Channel == "bili")
        {
            // A shared launcher entry is never a B-channel registration. Only
            // consider it when the local file itself identifies this channel.
            HypBinding? shared = null;
            try
            {
                var record = ReadHyp(variant);
                if (record.DirectoryFor(variant) is { } dir && Directory.Exists(dir) && OrdinaryFolder(dir))
                    shared = SharedCandidate(variant, dir, ReadText(Path.Join(dir, "config.ini"), 65536));
            }
            catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
            if (shared != null) yield return shared;
            yield break;
        }
        HypBinding? fallback;
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HYP_1_0_global", false);
            fallback = key == null ? null : StandardChannelFolder(variant, ReadValue(key, "InstallLocation"));
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { fallback = null; }
        if (fallback != null) yield return fallback;
    }

    internal static HypBinding? SharedCandidate(Product variant, string folder, string ini) =>
        variant.Channel == "bili" && variant.Id.Length != 0 && InstallPolicy.GameFolder(folder, variant) != null &&
        InstallPolicy.ReadConfig(ini, variant)?.Complete == true ? new("", folder) : null;

    public IEnumerable<string> AvailableChannels(Product game)
    {
        if (game.Channel != "cn" || !Product.Known(game)) yield break;
        foreach (string channel in new[] { "bili", "os" })
            if (Product.Variants(game, channel).Any(p => AlternateBindings(p).Any()))
                yield return channel;
    }

    public VerifiedFile ChannelGame(Product game, string channel, ProductionCatalog catalog)
    {
        if (game.Channel != "cn" || !Product.Known(game) || channel is not ("bili" or "os"))
            return new(Install.Rejected);
        foreach (var variant in Product.Variants(game, channel))
        {
            // Some regions share both their business key and executable name.
            // Always re-check the binary against that region's own release.
            foreach (var binding in AlternateBindings(variant).OrderByDescending(x => x.Biz.Length != 0)
                .DistinctBy(x => x.DirectoryFor(variant), StringComparer.OrdinalIgnoreCase))
            {
                if (binding.DirectoryFor(variant) is not { } path) continue;
                var result = VerifyFolder(variant, catalog[variant], path, binding: binding);
                if (result.Item.Ready && result.PathStillMatches) return result;
                result.Dispose();
            }
        }
        return new(Install.Missing);
    }

    private string ChannelSetting(Product game) => Path.Combine(settings!, "Games", game.Key + ".channel");

    public string? PreferredChannel(Product game)
    {
        if (settings == null || game.Channel != "cn" || !Product.Known(game)) return null;
        try
        {
            var path = ChannelSetting(game);
            if (!File.Exists(path) || !OrdinaryFolder(Path.GetDirectoryName(path)!)) return null;
            string name = ReadText(path, 16);
            return name is "cn" or "os" or "bili" ? name : null;
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return null; }
    }

    public bool SaveChannel(Product game, string channel)
    {
        if (settings == null || game.Channel != "cn" || !Product.Known(game) ||
            channel is not ("cn" or "os" or "bili")) return false;
        try
        {
            var path = ChannelSetting(game);
            var folder = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(folder);
            if (!OrdinaryFolder(folder) || (File.Exists(path) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)) return false;
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(Encoding.ASCII.GetBytes(channel));
                File.Move(tmp, path, true);
                return true;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return false; }
    }
}
