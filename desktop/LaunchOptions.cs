using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Lacr;

internal enum Mode { Normal = 0, Fps = 1, DirectX12 = 4 }

internal enum WindowStyleChoice { Default, Window, Borderless, Fullscreen }

internal readonly record struct LaunchDisplay(int Width, int Height, WindowStyleChoice Window, bool? Hdr)
{
    internal bool HasSize => Width != 0;
    internal bool Windowed => Window is WindowStyleChoice.Window or WindowStyleChoice.Borderless;
    internal bool Borderless => Window == WindowStyleChoice.Borderless;

    internal static LaunchDisplay? Parse(string size, string mode, string hdr, LaunchOptions launch)
    {
        static bool Dimension(string text, int min, int max, out int n) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n) &&
            n >= min && n <= max && text[0] != '0' && text.All(char.IsAsciiDigit);
        int width=0, height=0;
        if (size != "0x0" && (size.Split('x') is not [var w, var h] ||
            !Dimension(w,640,7680,out width) || !Dimension(h,360,4320,out height))) return null;
        WindowStyleChoice? window = mode switch {
            "default" => WindowStyleChoice.Default, "window" => WindowStyleChoice.Window,
            "borderless" => WindowStyleChoice.Borderless, "fullscreen" => WindowStyleChoice.Fullscreen,
            _ => null
        };
        if (window == null || hdr is not ("auto" or "on" or "off") ||
            hdr != "auto" && launch.Game.Key != "hk4e") return null;
        var display = new LaunchDisplay(width, height, window.Value, hdr == "auto" ? null : hdr == "on");
        if (launch.Game.Key == "hyg" && (launch.Mode != Mode.Fps || display.HasSize && !display.Windowed))
            return null;
        return display == default ? null : display;
    }
}

internal readonly record struct LaunchOptions(Product Game, Mode Mode, bool KeepHdr=true, int FpsTarget=120, bool MobileUi=false,
    LaunchDisplay Display=default)
{
    internal static bool ValidTarget(string game, int target) => game switch
    {
        "hk4e" or "hyg" => target is >= 30 and <= 240,
        "hkrpg" => target is 30 or 60 or 120,
        _ => false
    };

    internal static LaunchOptions? Parse(string command)
    {
        if (command.Length > 90) return null;
        var parts = command.Split(':');
        if (parts.Length < 6) return ParseBase(parts);
        if (parts.Length > 8 || parts[^4] != "display" || ParseBase(parts[..^4]) is not { } launch ||
            LaunchDisplay.Parse(parts[^3],parts[^2],parts[^1],launch) is not { } display) return null;
        // Display settings use the game's own HDR value, never the component's persistent override.
        return launch with { Display=display, KeepHdr=false };
    }

    internal static string? LinkedGenshin(string command)
    {
        int i=command.IndexOf(":bgi",StringComparison.Ordinal);
        if (i<0 || i+4!=command.Length && !command.AsSpan(i+4).StartsWith(":display:",StringComparison.Ordinal))
            return null;
        string raw=command.Remove(i,4);
        return Parse(raw) is { Game.Key:"hk4e" } ? raw : null;
    }

    private static LaunchOptions? ParseBase(string[] parts)
    {
        if (parts.Length is not (2 or 3 or 4) || parts[0] != "play" || Product.Find(parts[1]) is not { } game) return null;
        if (parts.Length == 2) return new(game, Mode.Normal);
        LaunchOptions? options = (game.Key, parts[2]) switch
        {
            ("hk4e" or "hkrpg" or "hyg", "fps") => new(game, Mode.Fps),
            ("hk4e", "fpsNoHdr") => new(game, Mode.Fps, KeepHdr:false),
            ("hk4e", "fpsMobile" or "fpsMobileNoHdr") when parts.Length == 4 =>
                new(game, Mode.Fps, KeepHdr:parts[2]=="fpsMobile", MobileUi:true),
            ("nap", "dx12") => new(game, Mode.DirectX12),
            _ => null
        };
        if (parts.Length == 3) return options;
        if (options is not { } selected || selected.Mode != Mode.Fps) return null;
        string value = parts[3];
        if (value.Length is not (2 or 3) || value[0]=='0' || !value.All(char.IsAsciiDigit) ||
            !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int target) || !ValidTarget(game.Key, target))
            return null;
        return selected with { FpsTarget = target };
    }

    internal string[] Arguments()
    {
        if (FrameTool.For(this)!=null) return [];
        List<string> args=[];
        if (Game.Key=="nap" && Mode==Mode.DirectX12) args.Add("-use-d3d12");
        if (Display.HasSize)
            args.AddRange(["-screen-width",Display.Width.ToString(CultureInfo.InvariantCulture),
                           "-screen-height",Display.Height.ToString(CultureInfo.InvariantCulture)]);
        if (Display.Windowed) args.AddRange(["-screen-fullscreen","0"]);
        if (Display.Borderless) args.Add("-popupwindow");
        if (Display.Window==WindowStyleChoice.Fullscreen) args.AddRange(["-screen-fullscreen","1","-window-mode","borderless"]);
        return args.ToArray();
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
            return key?.GetValue(Saved) is int marker && StarRailSettings.ValidMarker(marker) ? marker : null;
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

    // Save both numbers in one DWORD so a restart cannot pair a target with a stale backup.
    // The old plain FPS values (1–1000) always indicate a 120 FPS launch.
    private const int OriginalMask = 1023;
    internal static bool ValidMarker(int marker) => (marker & OriginalMask) is >= 1 and <= 1000 &&
        (marker >> 10) is 0 or 30 or 60;

    internal bool Apply(StarRailProfile profile, int target=120)
    {
        // Preset 0 is custom. Never change the user's preset or VSync.
        if (!LaunchOptions.ValidTarget("hkrpg", target) || Quality != 0 || PendingRestore || store.Read()?.SequenceEqual(profile.Bytes) != true) return false;
        if (profile.Fps == target) return true;
        byte[] requested = profile.WithFps(target);
        int marker = target == 120 ? profile.Fps : (target << 10) | profile.Fps;
        store.Original = marker;
        // Once reserved, even a failed write must go through the same exit
        // check before the caller may clear this marker.
        if (store.Original != marker || Quality != 0 || !store.Replace(profile.Bytes, requested)) return false;
        return store.Read()?.SequenceEqual(requested) == true && Quality == 0;
    }

    internal bool Restore()
    {
        if (store.Original is not int marker) return true;
        if (!ValidMarker(marker)) return false;
        int original = marker & OriginalMask, target = marker <= OriginalMask ? 120 : marker >> 10;
        var current = Current;
        if (current == null || store.Original != marker) return false;
        if (current.Fps == target)
        {
            if (!store.Replace(current.Bytes, current.WithFps(original))) return false;
            if (Current?.Fps != original) return false;
        }
        if (store.Original != marker) return false;
        store.Original = null;
        return !PendingRestore;
    }
}
