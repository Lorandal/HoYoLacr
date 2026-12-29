using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Lacr;

[Flags]
internal enum Mode { Normal = 0, Fps = 1, Mobile = 2, Both = Fps | Mobile, DirectX12 = 4, Touch = 8, TouchDx12 = Touch | DirectX12, TouchFps = Touch | Fps }

internal readonly record struct LaunchOptions(Product Game, Mode Mode, bool AlternateTouch=false, bool KeepHdr=true)
{
    internal static LaunchOptions? Parse(string command)
    {
        var parts = command.Split(':');
        if (parts.Length is not (2 or 3) || parts[0] != "play" || Product.Find(parts[1]) is not { } game) return null;
        if (parts.Length == 2) return new(game, Mode.Normal);
        return (game.Key, parts[2]) switch
        {
            ("hk4e" or "hkrpg" or "hyg", "fps") => new(game, Mode.Fps),
            ("hk4e" or "hkrpg", "mobile") => new(game, Mode.Mobile),
            ("hk4e" or "hkrpg", "both") => new(game, Mode.Both),
            ("hk4e", "fpsNoHdr") => new(game, Mode.Fps, KeepHdr:false),
            ("hk4e", "bothNoHdr") => new(game, Mode.Both, KeepHdr:false),
            ("hk4e", "mobileAlt") => new(game, Mode.Mobile, true),
            ("nap", "dx12") => new(game, Mode.DirectX12),
            ("hk4e" or "hkrpg" or "nap" or "hyg", "touch") => new(game, Mode.Touch),
            ("hkrpg" or "hyg", "touchFps") => new(game, Mode.TouchFps),
            ("nap", "touchDx12") => new(game, Mode.TouchDx12),
            _ => null
        };
    }

    internal string[] Arguments(StarRailProfile? graphics)
    {
        if (Game.Key == "nap" && Mode == Mode.DirectX12) return ["-use-d3d12"];
        if (!Mode.HasFlag(Mode.Mobile) || Game.Key == "hk4e" && Mode == Mode.Both) return [];
        if (Game.Key == "hk4e") return AlternateTouch ? ["-platform_type","CLOUD_THIRD_PARTY_MOBILE"] :
            ["use_mobile_platform","-is_cloud","1","-platform_type","CLOUD_THIRD_PARTY_MOBILE"];
        if (Game.Key != "hkrpg" || graphics == null) throw new InvalidDataException();
        var bytes = Mode.HasFlag(Mode.Fps) ? graphics.WithFps(120) : graphics.Bytes;
        return ["-is_cloud","1","-platform_type","CLOUD_WEB_TOUCH","-graphics_setting",Convert.ToBase64String(bytes)];
    }
}

internal sealed record StarRailProfile(byte[] Bytes, int Fps, int Start, int End)
{
    internal static StarRailProfile? Parse(byte[]? bytes)
    {
        if (bytes == null || bytes.Length is < 9 or > 8192) return null;
        ReadOnlySpan<byte> input = bytes;
        while (input.Length > 0 && input[^1] == 0) input = input[..^1];
        var reader = new Utf8JsonReader(input, new JsonReaderOptions { MaxDepth = 2 });
        try
        {
            int fps=0, start=-1, end=-1;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string key = reader.GetString()!;
                if (key.Length is 0 or > 96 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c=='_')
                    || !names.Add(key) || !reader.Read()) return null;
                if (reader.TokenType is not (JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False)) return null;
                if (key != "FPS") continue;
                if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out fps) || fps is < 1 or > 1000)
                    return null;
                start = (int)reader.TokenStartIndex;
                end = (int)reader.BytesConsumed;
            }
            return reader.TokenType == JsonTokenType.EndObject && !reader.Read() && start >= 0
                ? new(bytes, fps, start, end) : null;
        }
        catch (JsonException) { return null; }
    }

    internal byte[] WithFps(int fps)
    {
        if (fps is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(fps));
        return [.. Bytes[..Start],.. Encoding.ASCII.GetBytes(fps.ToString(CultureInfo.InvariantCulture)),.. Bytes[End..]];
    }
}

internal interface IGraphicsStore
{
    byte[]? Read();
    int? Quality { get; }
    int? Original { get; set; }
    bool Replace(byte[] previous, byte[] updated);
}

internal sealed class StarRailRegistry : IGraphicsStore
{
    private const string PathName = @"Software\miHoYo\崩坏：星穹铁道";
    private const string ValueName = "GraphicsSettings_Model_h2986158309";
    private const string QualityName = "GraphicsSettings_GraphicsQuality_h523255858";
    private const string LocalKey = @"Software\HOYO LACR+\Preferences";
    private const string Saved = "StarRailOriginalFps";

    public byte[]? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PathName, false);
        return key?.GetValue(ValueName) as byte[];
    }

    public int? Quality
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(PathName, false);
            return key?.GetValue(QualityName) as int?;
        }
    }

    public int? Original
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(LocalKey, false);
            return key?.GetValue(Saved) is int fps && fps is >= 1 and <= 1000 ? fps : null;
        }
        set
        {
            if (value is int n)
            {
                using var key = Registry.CurrentUser.CreateSubKey(LocalKey, true);
                key.SetValue(Saved, n, RegistryValueKind.DWord);
                key.Flush();
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(LocalKey, true);
                key?.DeleteValue(Saved, false);
            }
        }
    }

    public bool Replace(byte[] previous, byte[] updated)
    {
        using var key = Registry.CurrentUser.OpenSubKey(PathName, true);
        if (key?.GetValue(ValueName) is not byte[] current || !current.AsSpan().SequenceEqual(previous)) return false;
        key.SetValue(ValueName, updated, RegistryValueKind.Binary);
        return true;
    }
}

internal sealed class StarRailSettings(IGraphicsStore store)
{
    internal StarRailProfile? Current => StarRailProfile.Parse(store.Read());
    internal int? Quality => store.Quality;
    internal bool PendingRestore => store.Original.HasValue;

    internal bool Apply(StarRailProfile profile)
    {
        // Preset 0 is custom. Never change the user's preset or VSync.
        if (Quality != 0 || PendingRestore || store.Read()?.SequenceEqual(profile.Bytes) != true) return false;
        if (profile.Fps == 120) return true;
        byte[] requested = profile.WithFps(120);
        store.Original = profile.Fps;
        // Once reserved, even a failed write must go through the same exit
        // check before the caller may clear this marker.
        if (store.Original != profile.Fps || Quality != 0 || !store.Replace(profile.Bytes, requested)) return false;
        return store.Read()?.SequenceEqual(requested) == true && Quality == 0;
    }

    internal bool Restore()
    {
        if (store.Original is not int original) return true;
        var current = Current;
        if (current == null || store.Original != original) return false;
        if (current.Fps == 120)
        {
            if (!store.Replace(current.Bytes, current.WithFps(original))) return false;
            if (Current?.Fps != original) return false;
        }
        if (store.Original != original) return false;
        store.Original = null;
        return !PendingRestore;
    }
}
