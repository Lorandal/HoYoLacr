using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lacr;

// A local shortcut only. Never provision files, read the tool's configuration,
// pass game arguments or start a second game on its behalf.
internal sealed class ZzzLink(string root, IProgramStarter starter, string key = "nap")
{
    internal const string Releases = "https://github.com/ShadowLemoon/ZZZ-TouchLauncher/releases";
    internal static bool ReleasePage(string uri) => uri is Releases or
        "https://github.com/34736384/genshin-fps-unlock/releases/tag/v3.6.1" or
        "https://github.com/L1angYun/HSRUnlocker/releases" or
        "https://github.com/yamadafz/PetitPlanetTool/releases/tag/v2.5.16";
    private const string ProgramName = "ZZZTouchLauncher";
    internal const string Exe = ProgramName + ".exe";
    private const string GenshinExe = "unlockfps_nc_signed.exe";
    private const string RailExe = "HSRUnlocker.exe";
    private const string PlanetExe = "PetitPlanetTool_v2.5.16.exe";
    private const string PlanetLite = "PetitPlanetTool_v2.5.16_lite.exe";
    private readonly string[] names = key switch
    {
        "nap" => [Exe], "hk4e" => [GenshinExe], "hkrpg" => [RailExe], "hyg" => [PlanetExe, PlanetLite],
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };
    internal string PickerNames => string.Join("; ", names);
    internal string PickerFilter => PickerNames + "|" + string.Join(";", names);
    private sealed record Choice(string Path, string Digest);
    // Keep the existing ZZZ record and entropy. Each new choice is bound to its own game.
    private readonly byte[] purpose = System.Text.Encoding.UTF8.GetBytes(
        key == "nap" ? "LACR.ZzzLink.v1" : $"LACR.ZzzLink.{key}.v1");
    private string SettingsFile => Path.Combine(root, key == "nap" ? "ZZZTouchLauncher.link" : $"MobileLink.{key}.link");
    private Choice? choice;
    internal string? PathName => choice?.Path;

    internal string Read()
    {
        choice = null;
        try
        {
            if (!File.Exists(SettingsFile)) return "state";
            if (!RegisteredInstallations.OrdinaryFolder(root)) return "changed";
            using var file = RegisteredInstallations.OpenFile(SettingsFile, 16384);
            byte[] data = new byte[file.Length];
            file.ReadExactly(data);
            var saved = JsonSerializer.Deserialize<Choice>(
                ProtectedData.Unprotect(data, purpose, DataProtectionScope.CurrentUser));
            if (saved == null) return "state";
            if (saved is not { Path.Length: > 0, Digest.Length: 64 } ||
                Inspect(saved.Path, digest => saved.Digest == digest ? "ok" : "changed") != "ok")
                return "changed";
            choice = saved;
            return "state";
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "changed"; }
    }

    private string Save(Choice? next)
    {
        try
        {
            Directory.CreateDirectory(root);
            if (!RegisteredInstallations.OrdinaryFolder(root)) return "saveFailed";
            byte[] data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(next),
                purpose, DataProtectionScope.CurrentUser);
            ComponentFile.Write(SettingsFile, data, true);
            choice = next;
            return next == null ? "cleared" : "picked";
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "saveFailed"; }
    }

    internal string Clear() => Save(null);
    internal string Pick(string path) => Inspect(path, digest => Save(new(path, digest)));

    internal string Open(CancellationToken token)
    {
        if (choice is not { } selected) return "missing";
        string result = Inspect(selected.Path, digest =>
        {
            if (selected.Digest != digest) return "changed";
            if (token.IsCancellationRequested) return "cancelled";
            try
            {
                return starter.Start(new ProcessStartInfo(selected.Path)
                {
                    WorkingDirectory = Path.GetDirectoryName(selected.Path)!,
                    UseShellExecute = true
                }) > 0 ? "opened" : "failed";
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled"; }
            catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "failed"; }
        });
        if (result is not ("invalid" or "changed")) return result;
        choice = null;
        return "changed";
    }

    // Hash the complete set while it is open read-only. This detects changes
    // since selection, not the identity or trustworthiness of the publisher.
    private string Inspect(string path, Func<string,string> accept)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || path.Length > 490 || path.Length <= 3 ||
                !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.AsSpan(2).Contains(':') || path.Contains('/') || path.Contains('%') ||
                path.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
                !names.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) ||
                path != Path.GetFullPath(path)) return "invalid";
            string folder = Path.GetDirectoryName(path)!;
            if (folder[3..].Split('\\').Any(p => p.Length == 0 || p != p.Trim() || p.EndsWith('.') ||
                p.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                !RegisteredInstallations.OrdinaryFolder(folder)) return "invalid";

            // The launcher's private FPS copy has a managed auto-start profile and is never a shortcut.
            if (path.StartsWith(Path.Combine(root, "启动组件") + "\\", StringComparison.OrdinalIgnoreCase))
                return "invalid";
            using var exe = RegisteredInstallations.OpenFile(path, 64L << 20);
            if (key is "hk4e" or "hyg")
            {
                // Pin the exact user-facing releases, independent of future bundled component upgrades.
                string expected = key == "hk4e"
                    ? "9112FBE64C1CBA4A1537C4467AD153D9D37B2D50FAD5A70DE6A10CB8F09BBF8D"
                    : Path.GetFileName(path).Equals(PlanetLite, StringComparison.OrdinalIgnoreCase)
                        ? "0F33593056976078DEAC45F67882DF25593FE5EC3E122934AE31E8EE45026096"
                        : "85FFD6873B44FF8C428D9CDCCCD01DFF8297C2A5559234E2F119B09FF585DDB2";
                string digest = Convert.ToHexString(SHA256.HashData(exe));
                return digest == expected && WindowsTrust.SamePath(exe) ? accept(digest) : "invalid";
            }
            if (key == "hkrpg")
            {
                // The published WinUI app has a native GUI host and a separate managed assembly.
                using var assembly = RegisteredInstallations.OpenFile(Path.Combine(folder, "HSRUnlocker.dll"), 64L << 20);
                using var host = new PEReader(exe, PEStreamOptions.LeaveOpen);
                using var app = new PEReader(assembly, PEStreamOptions.LeaveOpen);
                static bool RailAssembly(PEReader pe)
                {
                    if (!pe.HasMetadata) return false;
                    var metadata = pe.GetMetadataReader();
                    return metadata.IsAssembly && metadata.GetString(metadata.GetAssemblyDefinition().Name) == "HSRUnlocker";
                }
                // A .NET WinExe can have a managed entry point even though its companion ends in .dll.
                if (!host.PEHeaders.IsExe || host.PEHeaders.PEHeader?.Subsystem != Subsystem.WindowsGui ||
                    !RailAssembly(app) || (host.HasMetadata ? !RailAssembly(host) :
                    FileVersionInfo.GetVersionInfo(path).ProductName != "HSRUnlocker")) return "invalid";
                exe.Position = assembly.Position = 0;
                using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                fingerprint.AppendData(SHA256.HashData(exe));
                fingerprint.AppendData(SHA256.HashData(assembly));
                return WindowsTrust.SamePath(exe) && WindowsTrust.SamePath(assembly)
                    ? accept(Convert.ToHexString(fingerprint.GetHashAndReset())) : "invalid";
            }
            using var core = RegisteredInstallations.OpenFile(Path.Combine(folder, "ZZZTouchCore.dll"), 64L << 20);
            using var runtime = RegisteredInstallations.OpenFile(Path.Combine(folder, "ZZZTouchRuntime.dll"), 64L << 20);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in new[] { exe, core, runtime })
            {
                using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
                if (pe.PEHeaders.PEHeader == null || (file == exe
                    ? !pe.PEHeaders.IsExe || pe.PEHeaders.PEHeader.Subsystem != Subsystem.WindowsCui
                    : !pe.PEHeaders.IsDll)) return "invalid";
                if (file == exe)
                {
                    // Exclude unrelated console applications renamed to match the picker.
                    if (!pe.HasMetadata) return "invalid";
                    var metadata = pe.GetMetadataReader();
                    if (!metadata.IsAssembly || metadata.GetString(metadata.GetAssemblyDefinition().Name) != ProgramName)
                        return "invalid";
                }
                file.Position = 0;
                hash.AppendData(SHA256.HashData(file));
            }
            if (!WindowsTrust.SamePath(exe) || !WindowsTrust.SamePath(core) ||
                !WindowsTrust.SamePath(runtime)) return "invalid";
            return accept(Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is BadImageFormatException) { return "invalid"; }
    }
}
