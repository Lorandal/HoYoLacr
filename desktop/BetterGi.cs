using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;

namespace Lacr;

// Use protocol registration for discovery only. The one supported argument is
// delivered directly to the approved executable, never to a URL handler.
internal sealed class BetterGi
{
    private const string Exe = "BetterGI.exe";
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\BetterGI";
    private const string Protocol = @"Software\Classes\BetterGI";
    private readonly Func<IEnumerable<string?>> candidates;
    private readonly IProgramStarter starter;
    private int launching;

    internal BetterGi() : this(() => Locations().Select(x => x.Path), new WindowsProgramStarter()) { }

    internal BetterGi(Func<IEnumerable<string?>> candidates, IProgramStarter starter)
    {
        this.candidates = candidates;
        this.starter = starter;
    }

    internal string? Discover()
    {
        try
        {
            foreach (string? candidate in candidates().Distinct(StringComparer.OrdinalIgnoreCase))
                if (Validate(candidate)) return candidate;
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { }
        return null;
    }

    internal bool Validate(string? path)
    {
        try
        {
            using var file = OpenChecked(path);
            return file != null;
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is BadImageFormatException) { return false; }
    }

    internal string Start(bool enabled, string? approvedPath = null, string? approvedDigest = null,
        Func<bool>? stillRunning = null)
    {
        if (!enabled) return "off";
        if (string.IsNullOrEmpty(approvedPath)) return "changed";
        if (Interlocked.Exchange(ref launching, 1) != 0) return "busy";
        try
        {
            // Keep the validated file open without write/delete sharing through ShellExecute.
            using var file = OpenChecked(approvedPath);
            if (file == null) return "changed";
            if (string.IsNullOrEmpty(approvedDigest) || !string.Equals(Digest(file), approvedDigest, StringComparison.Ordinal))
                return "changed";
            if (!WindowsTrust.SamePath(file)) return "changed";
            var request = new ProcessStartInfo(file.Name)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(file.Name)!
            };
            // BetterGI forwards activation to its existing instance, including
            // when the main window is open but capture has not yet started.
            request.ArgumentList.Add("bettergi://start");
            if (stillRunning != null && !stillRunning()) return "gameEnded";
            return starter.Start(request) > 0 ? "started" : "failed";
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled"; }
        catch (Win32Exception e) when (e.NativeErrorCode == 740) { return "elevationRequired"; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return "missing"; }
        catch (Exception e) when (e is BadImageFormatException or InvalidDataException) { return "changed"; }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "failed"; }
        finally { Volatile.Write(ref launching, 0); }
    }

    internal string? Fingerprint(string? path)
    {
        try
        {
            using var file = OpenChecked(path);
            return file == null ? null : Digest(file);
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is BadImageFormatException) { return null; }
    }

    private static string Digest(FileStream file)
    {
        file.Position = 0;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
    }

    internal static IEnumerable<(string Source, string? Path)> Locations()
    {
        // BetterGI's UrlProtocolHelper registers a quoted executable followed by "%1".
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            yield return ("protocol", Registered(hive, RegistryView.Registry64, true));
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                yield return ("uninstall", Registered(hive, view, false));
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(special, Environment.SpecialFolderOption.DoNotVerify);
            if (!string.IsNullOrEmpty(root)) yield return ("program-files", Path.Combine(root, "BetterGI", Exe));
        }
    }

    private static string? Registered(RegistryHive hive, RegistryView view, bool protocol)
    {
        static string? Read(RegistryKey? key, string name) =>
            key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(protocol ? Protocol : Uninstall, writable: false);
            if (key == null) return null;
            if (protocol)
            {
                if (Read(key, "URL Protocol") != "") return null;
                using var command = key.OpenSubKey(@"shell\open\command", writable: false);
                return ProtocolTarget(Read(command, ""));
            }
            return InstalledTarget(Read(key, "InstallLocation"), Read(key, "DisplayIcon"));
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return null; }
    }

    internal static string? ProtocolTarget(string? command)
    {
        const string tail = "\" \"%1\"";
        if (command == null || command.Length <= tail.Length + 1 || command[0] != '"' ||
            !command.EndsWith(tail, StringComparison.Ordinal)) return null;
        return Candidate(command[1..^tail.Length]);
    }

    internal static string? InstalledTarget(string? location, string? icon)
    {
        if (!string.IsNullOrWhiteSpace(location))
        {
            var path = Candidate(Path.Join(location.TrimEnd('\\'), Exe));
            if (path != null) return path;
        }
        if (string.IsNullOrEmpty(icon)) return null;
        if (icon.EndsWith(",0", StringComparison.Ordinal)) icon = icon[..^2];
        if (icon.Length >= 2 && icon[0] == '"' && icon[^1] == '"') icon = icon[1..^1];
        return Candidate(icon);
    }

    private static string? Candidate(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 490 || path.Length <= 3 + Exe.Length ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(2).Contains(':') || path.Contains('/') || path.Contains('%') ||
            path.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
            !path.EndsWith("\\" + Exe, StringComparison.OrdinalIgnoreCase)) return null;
        var folder = path[..^(Exe.Length + 1)];
        if (folder[3..].Split('\\').Any(part =>
                part.Length == 0 || part is "." or ".." || part != part.Trim() || part.EndsWith('.') ||
                part.Contains('~') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                part.Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase))) return null;
        return string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private static FileStream? OpenChecked(string? candidate)
    {
        var path = Candidate(candidate);
        if (path == null || !RegisteredInstallations.OrdinaryFolder(Path.GetDirectoryName(path)!)) return null;
        var file = RegisteredInstallations.OpenFile(path, 512L * 1024 * 1024);
        try
        {
            using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
            if (!pe.PEHeaders.IsExe || pe.PEHeaders.PEHeader?.Subsystem != Subsystem.WindowsGui)
                throw new InvalidDataException();
            // A product check prevents accidentally selecting a renamed application.
            // This is not a publisher signature, so the user approves the exact path.
            var info = FileVersionInfo.GetVersionInfo(file.Name);
            if (!string.Equals(info.ProductName, "BetterGI", StringComparison.OrdinalIgnoreCase) ||
                !(string.Equals(info.OriginalFilename, "BetterGI.dll", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(info.OriginalFilename, Exe, StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrWhiteSpace(info.FileVersion)) throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
