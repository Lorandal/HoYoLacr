using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal enum InstallStatus { Missing, Rejected, Update, Ready }

internal sealed record Install(InstallStatus Status, string? Path = null, string? Version = null,
    string? Latest = null, string? Preload = null, bool Online = false)
{
    internal static readonly Install Missing = new(InstallStatus.Missing);
    internal static readonly Install Rejected = new(InstallStatus.Rejected);
    internal bool Ready => Status == InstallStatus.Ready;
    internal string Failure { get; init; } = "folderRejected";
    internal bool Pinned { get; init; }
    internal bool Matches(Install prior) => Ready && prior.Ready && Version == prior.Version &&
        string.Equals(Path, prior.Path, StringComparison.OrdinalIgnoreCase);
}

internal sealed class VerifiedFile(Install item, FileStream? stream = null) : IDisposable
{
    internal Install Item { get; } = item;
    internal bool PathStillMatches => stream != null &&
        string.Equals(stream.Name, Item.Path, StringComparison.OrdinalIgnoreCase) && WindowsTrust.SamePath(stream);
    public void Dispose() => stream?.Dispose();
}

internal interface IInstallSource
{
    VerifiedFile Game(Product game, PublicBuild release);
    VerifiedFile Official();
}

internal static class InstallPolicy
{
    private static readonly Regex NonPublic = new(
        @"beta|alpha|internal|experimental|trial|preview|staging|devbuild|canary|sandbox|test|global|overseas|bilibili|genshinimpact\.exe|(?:^|[ \\/_-])[cp]bt[0-9]*|测试|測試|内测|内測|先行|体验|體驗|先锋|保密|前瞻|封闭|开发|国际服|渠道服|哔哩|私服",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    internal static string? NormalizeFolder(string path, string? expectedLeaf = null)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 480 || path != path.Trim()) return null;
        path = path.Replace('/', '\\').TrimEnd('\\');
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.AsSpan(2).Contains(':') || NonPublic.IsMatch(path.Normalize(NormalizationForm.FormKC))) return null;
        if (path[3..].Split('\\').Any(part => part is "" or "." or ".." || part.EndsWith('.') ||
            part.EndsWith(' ') || part.Contains('~') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return null;
        if (expectedLeaf != null && !string.Equals(Path.GetFileName(path), expectedLeaf, StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    internal static string? GameFolder(string path, Product game)
    {
        if (!Product.All.Contains(game) || NormalizeFolder(path) is not string folder) return null;
        return Product.All.Any(p => p != game && string.Equals(p.Folder, Path.GetFileName(folder),
            StringComparison.OrdinalIgnoreCase)) ? null : folder;
    }

    internal static bool MatchesExecutable(Product game, string path, VerifiedFile? verified)
    {
        if (Path.GetFileName(path) != game.Exe || GameFolder(Path.GetDirectoryName(path) ?? "", game) is not string root ||
            !string.Equals(path, Path.Combine(root, game.Exe), StringComparison.OrdinalIgnoreCase)) return false;
        if (verified == null) return string.Equals(Path.GetFileName(root), game.Folder, StringComparison.OrdinalIgnoreCase);
        return verified.Item.Ready && verified.PathStillMatches &&
            string.Equals(verified.Item.Path, path, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? ParseIni(string content, Product game, string? productionInfo = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool general = false, seen = false;
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('['))
            {
                general = line.Equals("[General]", StringComparison.OrdinalIgnoreCase);
                if (general && seen) return null;
                if (general) seen = true;
                continue;
            }
            if (!general) continue;
            int separator = line.IndexOf('=');
            if (separator <= 0 || !fields.TryAdd(line[..separator].Trim(), line[(separator + 1)..].Trim())) return null;
        }
        string? version = fields.GetValueOrDefault("game_version");
        if (!Product.IsVersion(version) || fields.GetValueOrDefault("channel") != "1"
            || fields.GetValueOrDefault("sub_channel") != "1" || fields.GetValueOrDefault("cps") is not ("mihoyo" or "hyp_mihoyo")
            || (fields.TryGetValue("game_biz", out var biz) && biz != game.Biz)
            || (fields.TryGetValue("game_id", out var id) && id != game.Id)) return null;
        // Older launcher configurations can omit the attribution object.
        // Require the exact CN retail build marker in addition to all channel fields.
        if (!fields.TryGetValue("uapc", out string? uapc) || uapc.Length == 0)
            return game.Key == "nap" && productionInfo == "CNPRODWin" + version ? version : null;
        try
        {
            if (game.Key == "nap" && uapc.StartsWith('"'))
                uapc = JsonSerializer.Deserialize<string>(uapc) ?? "";
            using var json = JsonDocument.Parse(uapc, new JsonDocumentOptions { MaxDepth = 12 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            int matches = 0;
            foreach (var value in json.RootElement.EnumerateObject())
            {
                if (value.Name == game.Biz && value.Value.ValueKind == JsonValueKind.Object) matches++;
                else if (value.Name != "hyp") return null;
            }
            return matches == 1 ? version : null;
        }
        catch (JsonException) { return null; }
    }

    internal static string? RegisteredNapVersion(Product game, string root, string biz, string registered, string info)
    {
        const string prefix = "CNPRODWin";
        if (game.Key != "nap" || biz != game.Biz || !info.StartsWith(prefix, StringComparison.Ordinal) ||
            !string.Equals(root, GameFolder(registered, game), StringComparison.OrdinalIgnoreCase)) return null;
        string version = info[prefix.Length..];
        return Product.IsVersion(version) ? version : null;
    }

    internal static bool ProductMatches(string text, Product game)
    {
        var lines = text.Trim().Replace("\r", "").Split('\n');
        return lines.Length == 2 && lines[0] == "miHoYo" && (lines[1] == game.Title ||
            game.Key == "nap" && lines[1] is "ZenlessZoneZero" or "Zenless Zone Zero");
    }

    internal static bool ExpectedDigest(Product game, PublicBuild release, string? digest)
        => release.Md5 != null ? release.Md5.Equals(digest, StringComparison.OrdinalIgnoreCase)
            : game.PublishedDigest == null;

    internal static bool SafeFailure(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or
        System.Security.SecurityException or ArgumentException or NotSupportedException or InvalidOperationException or
        CryptographicException or JsonException or RegexMatchTimeoutException or System.ComponentModel.Win32Exception;
}

internal interface IGameFolders
{
    string Choose(Product game, string? folder, PublicBuild release);
}

internal sealed class RegisteredInstallations(string? settings = null) : IInstallSource, IGameFolders
{
    private const string HypRoot = @"Software\miHoYo\HYP\1_1";
    private const string HypUninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HYP_1_1_cn";

    private static string ReadValue(RegistryKey key, string name)
        => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";

    internal static bool OrdinaryFolder(string folder)
    {
        if (!WindowsTrust.IsNativeDrive(folder[..3])) return false;
        string current = folder[..3];
        foreach (var part in folder[3..].Split('\\'))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Directory))
                != FileAttributes.Directory) return false;
        }
        return true;
    }

    internal static FileStream OpenFile(string path, long limit)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException();
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        try
        {
            if (file.Length is <= 0 || file.Length > limit || !WindowsTrust.SamePath(file)) throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static string ReadText(string path, int limit)
    {
        using var reader = new StreamReader(OpenFile(path, limit), new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }

    private string Setting(Product game) => Path.Combine(settings!, "Games", game.Key + ".txt");

    public string Choose(Product game, string? folder, PublicBuild release)
    {
        if (settings == null || !Product.All.Contains(game)) return "folderRejected";
        try
        {
            string destination = Setting(game);
            if (folder == null)
            {
                if (File.Exists(destination)) File.Delete(destination);
                return "folderReset";
            }
            using var selected = VerifyFolder(game, release, folder);
            if (selected.Item.Status == InstallStatus.Update) return "update";
            if (!selected.Item.Ready) return selected.Item.Failure;
            if (!selected.PathStillMatches) return "folderPath";
            string location = Path.GetDirectoryName(selected.Item.Path!)!;
            string directory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);
            if (!OrdinaryFolder(directory)) return "folderSaveFailed";
            var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, location, new UTF8Encoding(false));
                File.Move(temp, destination, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return "folderLinked";
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return "folderSaveFailed"; }
    }

    public VerifiedFile Game(Product game, PublicBuild release)
    {
        if (!Product.All.Contains(game)) return new(Install.Rejected);
        bool pinned = settings != null && File.Exists(Setting(game));
        try
        {
            if (pinned)
            {
                if (!OrdinaryFolder(Path.GetDirectoryName(Setting(game))!))
                    return new(Install.Rejected with { Pinned = true });
                return VerifyFolder(game, release, ReadText(Setting(game), 2048), true);
            }
            using var key = Registry.CurrentUser.OpenSubKey($@"{HypRoot}\{game.Biz}", writable: false);
            if (key == null) return new(Install.Missing);
            if (ReadValue(key, "GameBiz") != game.Biz) return new(Install.Rejected);
            string path = ReadValue(key, "GameInstallPath");
            if (path.Length == 0) return new(Install.Missing);
            return VerifyFolder(game, release, path);
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return new(Install.Rejected with { Pinned = pinned }); }
    }

    internal static VerifiedFile VerifyFolder(Product game, PublicBuild release, string path, bool pinned = false)
    {
        FileStream? file = null;
        var rejected = Install.Rejected with { Pinned = pinned, Failure = "folderPath" };
        try
        {
            string? root = InstallPolicy.GameFolder(path, game);
            if (root == null || !OrdinaryFolder(root)) return new(rejected);
            if (!pinned && !File.Exists(Path.Join(root, game.Exe)))
            {
                rejected = rejected with { Failure = "folderExe" };
                root = InstallPolicy.NormalizeFolder(Path.Join(root, game.Folder), game.Folder);
                if (root == null || !OrdinaryFolder(root)) return new(rejected);
            }

            rejected = rejected with { Failure = "folderConfig" };
            string? version;
            bool fromRegistration = false;
            string VersionInfo() => ReadText(Path.Join(root, "version_info"), 128).TrimEnd('\r', '\n');
            try
            {
                string config = ReadText(Path.Join(root, "config.ini"), 65536);
                version = InstallPolicy.ParseIni(config, game);
                if (version == null && game.Key == "nap")
                {
                    rejected = rejected with { Failure = "folderChannel" };
                    version = InstallPolicy.ParseIni(config, game, VersionInfo());
                }
            }
            catch (FileNotFoundException) when (game.Key == "nap" && rejected.Failure == "folderConfig")
            {
                // Only the official 1_1 registration for this exact folder can replace a missing INI.
                // Never fall back for invalid, inaccessible or conflicting configuration.
                using var key = Registry.CurrentUser.OpenSubKey($@"{HypRoot}\{game.Biz}", writable: false);
                if (key == null) return new(rejected);
                version = InstallPolicy.RegisteredNapVersion(game, root, ReadValue(key, "GameBiz"),
                    ReadValue(key, "GameInstallPath"), VersionInfo());
                if (version == null) return new(rejected);
                fromRegistration = true;
            }
            if (version == null) return new(rejected with { Failure = "folderChannel" });
            if (Version.Parse(version) > Version.Parse(release.Version)) return new(rejected with { Failure = "folderVersion" });
            rejected = rejected with { Failure = "folderIdentity" };
            string data = Path.Join(root, Path.GetFileNameWithoutExtension(game.Exe) + "_Data");
            if (!OrdinaryFolder(data)) return new(rejected);
            string identity = ReadText(Path.Join(data, "app.info"), 1024);
            if (!InstallPolicy.ProductMatches(identity, game) ||
                (fromRegistration && !identity.Trim().EndsWith("\n" + game.Title, StringComparison.Ordinal)))
                return new(rejected);

            rejected = rejected with { Failure = "folderExe" };
            string exe = Path.Join(root, game.Exe);
            file = OpenFile(exe, 2L * 1024 * 1024 * 1024);
            rejected = rejected with { Failure = "folderSignature" };
            if (!WindowsTrust.Publisher(file)) return new(rejected);
            if (version != release.Version)
                return new(new Install(InstallStatus.Update, Version: version, Latest: release.Version, Online: release.Online) { Pinned = pinned });

            rejected = rejected with { Failure = "folderDigest" };
            if (release.Md5 == null && game.PublishedDigest != null) return new(rejected with { Failure = "folderCatalog" });
            string? digest = null;
            if (release.Md5 != null)
            {
                file.Position = 0;
                digest = Convert.ToHexString(MD5.HashData(file));
            }
            if (!InstallPolicy.ExpectedDigest(game, release, digest)) return new(rejected);
            var result = new VerifiedFile(new Install(InstallStatus.Ready, exe, version, release.Version, release.Preload, release.Online) { Pinned = pinned }, file);
            file = null;
            return result;
        }
        catch (UnauthorizedAccessException) { return new(rejected with { Failure = "folderAccess" }); }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return new(rejected); }
        finally { file?.Dispose(); }
    }

    public VerifiedFile Official()
    {
        FileStream? file = null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(HypUninstall, writable: false);
            if (key == null) return new(Install.Missing);
            if (ReadValue(key, "DisplayName") != "米哈游启动器") return new(Install.Rejected);
            string? root = InstallPolicy.NormalizeFolder(ReadValue(key, "InstallLocation"));
            if (root == null || !OrdinaryFolder(root)) return new(Install.Rejected);
            string exe = Path.Join(root, "launcher.exe");
            if (!ReadValue(key, "DisplayIcon").Trim('"').Replace('/', '\\').Equals(exe, StringComparison.OrdinalIgnoreCase))
                return new(Install.Rejected);
            file = OpenFile(exe, 512L * 1024 * 1024);
            if (!WindowsTrust.Publisher(file)) return new(Install.Rejected);
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (info.ProductName != "米哈游启动器" || info.CompanyName != "miHoYo") return new(Install.Rejected);
            var result = new VerifiedFile(new Install(InstallStatus.Ready, exe, info.FileVersion), file);
            file = null;
            return result;
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return new(Install.Rejected); }
        finally { file?.Dispose(); }
    }
}
