using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using static Lacr.ComponentFile;

namespace Lacr;

internal readonly record struct TouchAccess(bool Enabled, bool Nap = false, bool Planet = false, bool Genshin = false, bool Rail = false)
{
    internal bool Allows(string game) => Enabled && (game switch
    {
        "nap" => Nap, "hyg" => Planet, "hk4e" => Genshin, "hkrpg" => Rail, _ => false
    });
}

internal sealed class TouchPreferences(string? root)
{
    private const string FileName = "touch-permission.txt";
    private const string Grant = "TouchUILaunch/" + TouchTool.Version + "/consent-v2";
    internal TouchAccess Current { get; private set; }
    internal static bool Accepts(string command) => command is "touch:confirm" or "touch:disable" or
        "touch:nap:on" or "touch:nap:off" or "touch:hyg:on" or "touch:hyg:off" or
        "touch:hk4e:on" or "touch:hk4e:off" or "touch:hkrpg:on" or "touch:hkrpg:off";

    private static string Encode(TouchAccess value) => !value.Enabled ? "off" : Grant +
        (value.Nap ? "/nap" : "") + (value.Planet ? "/hyg" : "") +
        (value.Genshin ? "/hk4e" : "") + (value.Rail ? "/hkrpg" : "");

    internal TouchAccess Load()
    {
        Current = default;
        if (root == null) return Current;
        try
        {
            var path = Path.Combine(root, FileName);
            if (!File.Exists(path) || !Path.IsPathFullyQualified(root) || !RegisteredInstallations.OrdinaryFolder(root)) return Current;
            using var stream = RegisteredInstallations.OpenFile(path, 80);
            using var reader = new StreamReader(stream, Encoding.ASCII, false);
            // An old two-game consent cannot enable a new game. Reject unknown or duplicate keys.
            var raw = reader.ReadToEnd();
            var parts = raw.Split('/');
            var parsed = new TouchAccess(true, parts.Contains("nap"), parts.Contains("hyg"),
                parts.Contains("hk4e"), parts.Contains("hkrpg"));
            if (raw == Encode(parsed)) Current = parsed;
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { }
        return Current;
    }

    internal string Apply(string command)
    {
        if (root == null || !Accepts(command)) return "touchLocked";
        var access = Load();
        if (!access.Enabled && command != "touch:confirm" && command != "touch:disable") return "touchLocked";
        var next = command switch
        {
            "touch:confirm" => new TouchAccess(true),
            "touch:disable" => default,
            "touch:nap:on" or "touch:nap:off" => access with { Nap = command == "touch:nap:on" },
            "touch:hyg:on" or "touch:hyg:off" => access with { Planet = command == "touch:hyg:on" },
            "touch:hk4e:on" or "touch:hk4e:off" => access with { Genshin = command == "touch:hk4e:on" },
            "touch:hkrpg:on" or "touch:hkrpg:off" => access with { Rail = command == "touch:hkrpg:on" },
            _ => throw new InvalidOperationException()
        };
        try
        {
            if (!Path.IsPathFullyQualified(root) || !RegisteredInstallations.OrdinaryFolder(root)) return "touchSaveFailed";
            var value = Encode(next);
            Write(Path.Combine(root, FileName), Encoding.ASCII.GetBytes(value), true);
            if (Load() != next) return "touchSaveFailed";
            return command switch
            {
                "touch:confirm" => "touchEnabled",
                "touch:disable" => "touchDisabled",
                _ => "touchSaved"
            };
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "touchSaveFailed"; }
    }
}

internal sealed class TouchTool : IDisposable
{
    internal const string Version = "0.7.0";
    internal const string ProgramName = "TouchUILaunch.exe";
    private const string LibraryName = "TouchUILaunch.dll";
    private const string Archive = "TouchUILaunch-v0.7.0-win-x64-standard.zip";
    private const string ArchiveHash = "437F1C434F2C60A138609E363D9EE806A80E63A5E0E272ECFC683A2A0B5CFF65";
    private const string ProgramHash = "F4FF443AF7DEE048B4088FC80C36C2676D8542128BF78D70F44AE783597364FC";
    private const string LibraryHash = "6F30628FE2533D0F3FA3D5987DFE6CA2C2173F6355503E3318B448D4D02BA39F";
    private readonly FileStream program, library;
    internal string PathName => program.Name;
    internal bool Unchanged => WindowsTrust.SamePath(program) && WindowsTrust.SamePath(library);

    internal static string[] Arguments(LaunchOptions options, string path, VerifiedFile? verified = null)
    {
        var game = options.Game;
        if (game != Product.Find(game.Key) || !InstallPolicy.MatchesExecutable(game, path, verified))
            throw new InvalidDataException();
        return (game.Key, options.Mode) switch
        {
            ("hk4e", Mode.Touch) => ["--GI", "--game", path],
            ("hkrpg", Mode.Touch or Mode.TouchFps) => ["--SR", "--game", path],
            ("nap", Mode.Touch) => ["--ZZZ", "--game", path],
            ("nap", Mode.TouchDx12) => ["--ZZZ", "--game", path, "--extra", "-use-d3d12"],
            ("hyg", Mode.Touch or Mode.TouchFps) => ["--PP", "--game", path],
            _ => throw new InvalidDataException()
        };
    }

    private static ZipArchive OpenArchive()
    {
        var bytes = Resource(Archive);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != ArchiveHash) throw new InvalidDataException();
        return new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
    }

    private static byte[] Read(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException();
        if (entry.Length is <= 0 or > 1048576) throw new InvalidDataException();
        using var source = entry.Open();
        var bytes = new byte[entry.Length];
        source.ReadExactly(bytes);
        return bytes;
    }

    internal static string Licenses()
    {
        using var zip = OpenArchive();
        return Notices(zip);
    }

    private static string Notices(ZipArchive zip)
    {
        var text = new StringBuilder($"TouchUILaunch {Version} · Standard\nhttps://github.com/Jerry12228/TouchUILaunch/tree/{Version}\n");
        foreach (string name in new[] { "DISCLAIMER.md", "THIRD-PARTY-NOTICES.txt", "LICENSE", "licenses/gi_sr/LICENSE.txt", "licenses/hde64/LICENSE.txt", "licenses/minhook/LICENSE.txt" })
            text.AppendLine(name).AppendLine(Encoding.UTF8.GetString(Read(zip, name)));
        return text.ToString();
    }

    internal TouchTool(string root)
    {
        string dir = DirectoryFor(root, "TouchUILaunch-" + Version);
        foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
        {
            var name = Path.GetFileName(entry);
            var attrs = File.GetAttributes(entry) & (FileAttributes.ReparsePoint | FileAttributes.Directory);
            if (name == "logs" && attrs == FileAttributes.Directory) continue;
            if (attrs != 0 || name is not (ProgramName or LibraryName or "LICENSE.txt")) throw new InvalidDataException();
        }
        using var zip = OpenArchive();
        var license = Path.Combine(dir, "LICENSE.txt");
        if (!File.Exists(license)) Write(license, Encoding.UTF8.GetBytes(Notices(zip)), false);
        program = OpenVerified(Path.Combine(dir, ProgramName), ProgramHash, () => Read(zip, ProgramName));
        try { library = OpenVerified(Path.Combine(dir, LibraryName), LibraryHash, () => Read(zip, LibraryName)); }
        catch { program.Dispose(); throw; }
    }

    public void Dispose()
    {
        library.Dispose();
        program.Dispose();
    }
}
