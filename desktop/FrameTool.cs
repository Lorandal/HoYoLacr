using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using static Lacr.ComponentFile;
using System.Text.Json;

namespace Lacr;

internal sealed class FrameIntegrityException(bool unexpected=false) : IOException
{
    internal bool Unexpected { get; }=unexpected;
}

internal sealed record FrameTool(string Key, string Version, string Exe, string Settings, string Digest)
{
    internal static readonly FrameTool Genshin = new("hk4e", "3.6.1", "unlockfps_nc_signed.exe", "fps_config.json",
        "9112FBE64C1CBA4A1537C4467AD153D9D37B2D50FAD5A70DE6A10CB8F09BBF8D");
    internal static readonly FrameTool Planet = new("hyg", "1.2.1", "PetitPlanetFPSUnlocker.exe", "PetitPlanetFPSUnlocker.json",
        "1643F825FB5983501D36CEA752B5574710BF5C1E7E41150D71FCDB4FFF78271C");

    internal static FrameTool? For(LaunchOptions options) => (options.Game.Key, options.Mode) switch
    {
        ("hk4e", Mode.Fps) => Genshin,
        ("hyg", Mode.Fps) when !options.MobileUi => Planet,
        _ => null
    };

    internal byte[] Profile(LaunchOptions options, string path, VerifiedFile? verified = null)
    {
        Product game = options.Game;
        if (For(options) != this || game != Product.Find(Key) || !LaunchOptions.ValidTarget(Key, options.FpsTarget) ||
            !InstallPolicy.MatchesExecutable(game, path, verified))
            throw new InvalidDataException();
        if (this == Genshin)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new
            {
                GamePath = path, FPSTarget = options.FpsTarget, AutoStart = true, AutoClose = true,
                StartMinimized = true, UsePowerSave = false, AdditionalCommandLine = "",
                UseMobileUI = options.MobileUi, UseHDR = options.KeepHdr,
                Fullscreen = !options.Display.Windowed, PopupWindow = options.Display.Borderless,
                IsExclusiveFullscreen = false, UseCustomRes = options.Display.HasSize,
                CustomResX = options.Display.HasSize ? options.Display.Width : 1920,
                CustomResY = options.Display.HasSize ? options.Display.Height : 1080
            });
        }
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            GamePath = path, FPSTarget = options.FpsTarget, AutoStart = true, AutoClose = true,
            StartMinimized = true, UsePowerSave = false, AdditionalCommandLine = "",
            Fullscreen = !options.Display.Windowed, BorderlessWindowed = options.Display.Borderless,
            IsExclusiveFullscreen = false, UseCustomRes = options.Display.HasSize,
            CustomResX = options.Display.HasSize ? options.Display.Width : 1920,
            CustomResY = options.Display.HasSize ? options.Display.Height : 1080
        });
    }

    internal ProcessStartInfo StartInfo(string component, string runtimeRoot)
    {
        if (Path.GetFileName(component) != Exe || !Path.IsPathFullyQualified(component))
            throw new InvalidDataException();
        var request = new ProcessStartInfo(component)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(component)!
        };
        request.Environment["DOTNET_ROOT_X64"] = runtimeRoot;
        request.Environment["DOTNET_ROLL_FORWARD"] = "Major";
        return request;
    }

    internal bool Conflict()
    {
        static bool Exists(string image)
        {
            Process[] instances = Process.GetProcessesByName(image);
            foreach (var process in instances) process.Dispose();
            return instances.Length != 0;
        }
        return Key == "hk4e"
            ? Exists("YuanShen") || Exists("GenshinImpact") || Exists("unlockfps_nc") || Exists("unlockfps_nc_signed")
            : Exists("PetitPlanet") || Exists("PetitPlanetFPSUnlocker");
    }

    internal static string Licenses() =>
        "Genshin FPS Unlocker " + Genshin.Version + "\nhttps://github.com/34736384/genshin-fps-unlock\n" +
        System.Text.Encoding.UTF8.GetString(Resource("hk4e.LICENSE.txt")) + "\nPetitPlanet FPS Unlocker " + Planet.Version +
        "\nhttps://github.com/AizawaHikaru233/PetitPlanet_fps_unlock\n" +
        System.Text.Encoding.UTF8.GetString(Resource("hyg.LICENSE.txt")) + "\n";

    internal void ValidateDirectory(string dir)
    {
        if(!RegisteredInstallations.OrdinaryFolder(dir))throw new FrameIntegrityException(true);
        foreach(string entry in Directory.EnumerateFileSystemEntries(dir))
        {
            if((File.GetAttributes(entry)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new FrameIntegrityException(true);
            string name=Path.GetFileName(entry);
            if(name==Exe||name==Settings||name=="LICENSE.txt")continue;
            if(this!=Genshin||Version!="3.6.1"||name!="UnlockerStub.dll")throw new FrameIntegrityException(true);
            if(new FileInfo(entry).Length!=940032)throw new FrameIntegrityException();
            using var generated=RegisteredInstallations.OpenFile(entry,940032);
            if(Convert.ToHexString(SHA256.HashData(generated))!="2E86006B017E3D6667AB795348927219602255209A9C566D9B16F315CA03C497")
                throw new FrameIntegrityException();
        }
    }

    internal FileStream Prepare(string root, LaunchOptions options, string path, VerifiedFile verified)
    {
        var profile = Profile(options, path, verified);
        string dir = DirectoryFor(root, Key + "-" + Version);
        ValidateDirectory(dir);
        string binary = Path.Combine(dir, Exe);
        FileStream file;
        try { file = OpenVerified(binary, Digest, () => Resource(Exe)); }
        catch(InvalidDataException){throw new FrameIntegrityException();}
        try
        {
            string license = Path.Combine(dir, "LICENSE.txt");
            if (!File.Exists(license)) Write(license, Resource(Key + ".LICENSE.txt"), false);
            Write(Path.Combine(dir, Settings), profile, true);
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
