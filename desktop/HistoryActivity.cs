using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Lacr;

// A marker change can distinguish the active partition when data_2 has not
// been rewritten. It says nothing about a particular page, account or grant.
internal static class HistoryActivity
{
    internal const int MaxFolders = 32;
    private const long MaxDataBytes = 256L * 1024 * 1024;
    private const string InputName = "LACR_ACTIVITY_FOLDERS";

    // Fixed program. Directory names are data in the child's private environment,
    // never script text or command-line arguments. No modules or file contents.
    private const string Probe = """
        $ErrorActionPreference = 'Stop'
        $PSModuleAutoLoadingPreference = 'None'
        try {
            foreach ($dir in $env:LACR_ACTIVITY_FOLDERS.Split([char]10)) {
                $values = @(0L, 0L, 0L)
                $names = @('index', 'data_1', 'data_2')
                for ($i = 0; $i -lt 3; $i++) {
                    $file = [IO.FileInfo]::new([IO.Path]::Combine($dir, $names[$i]))
                    if (!$file.Exists) { continue }
                    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { exit 2 }
                    if ($file.Length -le 0) { continue }
                    if ($i -eq 2) { $values[$i] = $file.Length }
                    else { $values[$i] = $file.LastWriteTimeUtc.Ticks }
                }
                [Console]::WriteLine(($values -join '|'))
            }
        } catch { exit 1 }
        """;

    internal static async Task<int?> Locate(string[] folders, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (folders.Length is < 1 or > MaxFolders) return null;
        string[] snapshot = (string[])folders.Clone();
        return await Bounded(token => Query(snapshot, token), TimeSpan.FromSeconds(6), ct).ConfigureAwait(false);
    }

    internal static async Task<int?> Bounded(Func<CancellationToken, Task<int?>> query,
        TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var token = limit.Token;
        try
        {
            var result = await Task.Run(() => query(token), token).WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or Win32Exception or CryptographicException or InvalidOperationException
            or System.Security.SecurityException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static bool ValidLayout(string[] folders)
    {
        if (folders.Length is < 1 or > MaxFolders) return false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? root = null;
        int chars = 0;
        foreach (string path in folders)
        {
            if (string.IsNullOrEmpty(path) || path.Length is < 4 or > 1023 || (chars += path.Length) > 16000 ||
                !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.AsSpan(2).ContainsAny(':', '/') || path.Any(char.IsControl) ||
                path.Split('\\').Any(p => p.EndsWith(' ') || p.EndsWith('.')) ||
                Path.GetFullPath(path) != path || !seen.Add(path)) return false;
            var leaf = new DirectoryInfo(path);
            if (!leaf.Name.Equals("Cache_Data", StringComparison.OrdinalIgnoreCase) ||
                leaf.Parent is not { } parent || !parent.Name.Equals("Cache", StringComparison.OrdinalIgnoreCase) ||
                parent.Parent is not { } folder) return false;
            if (Version.TryParse(folder.Name, out _) && folder.Name.All(c => char.IsAsciiDigit(c) || c == '.'))
                folder = folder.Parent!;
            if (folder == null || !folder.Name.Equals("webCaches", StringComparison.OrdinalIgnoreCase) ||
                folder.Parent is not { } game ||
                !(game.Name.Equals("YuanShen_Data", StringComparison.OrdinalIgnoreCase) ||
                  game.Name.Equals("StarRail_Data", StringComparison.OrdinalIgnoreCase) ||
                  game.Name.Equals("ZenlessZoneZero_Data", StringComparison.OrdinalIgnoreCase))) return false;
            root ??= folder.FullName;
            if (!root.Equals(folder.FullName, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static bool PlainFolder(string path)
    {
        var dir = new DirectoryInfo(path);
        if (dir.Parent is { } parent && !PlainFolder(parent.FullName)) return false;
        return dir.Exists && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private static async Task<int?> Query(string[] folders, CancellationToken ct)
    {
        if (!ValidLayout(folders) || !WindowsTrust.IsNativeDrive(Path.GetPathRoot(folders[0])!) ||
            !folders.All(PlainFolder)) return null;
        ct.ThrowIfCancellationRequested();
        string exe = WindowsTrust.SystemPowerShellPath;
        using var binary = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!WindowsTrust.SystemPowerShell(binary)) return null;
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.ASCII, StandardErrorEncoding = Encoding.ASCII
        };
        foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", Probe })
            start.ArgumentList.Add(arg);
        start.Environment[InputName] = string.Join('\n', folders);
        using var process = new Process { StartInfo = start };
        ct.ThrowIfCancellationRequested();
        if (!process.Start()) return null;
        try
        {
            // Bound both pipes. Do not copy arbitrary errors into messages or logs.
            var output = new char[folders.Length * 64 + 1];
            var read = process.StandardOutput.ReadBlockAsync(output.AsMemory(), ct);
            var errors = process.StandardError.ReadBlockAsync(new char[1].AsMemory(), ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            int count = await read.ConfigureAwait(false);
            if (await errors.ConfigureAwait(false) != 0 || count == output.Length || process.ExitCode != 0)
                return null;
            ct.ThrowIfCancellationRequested();
            var index = Select(new string(output, 0, count), folders.Length, DateTime.UtcNow);
            return index is int i && PlainFolder(folders[i]) ? index : null;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        }
    }

    internal static int? Select(string text, int count, DateTime utcNow)
    {
        if (count is < 1 or > MaxFolders || text.Length > count * 64) return null;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length != count + 1 || lines[^1] != "") return null;
        long earliest = utcNow.AddHours(-2).Ticks, best = 0;
        int? winner = null;
        for (int i = 0; i < count; i++)
        {
            var fields = lines[i].Split('|');
            if (fields.Length != 3 || !Number(fields[0], out long index) ||
                !Number(fields[1], out long data1) || !Number(fields[2], out long bytes)) return null;
            long stamp = Math.Max(index, data1);
            if (stamp > utcNow.Ticks) return null;
            if (stamp < earliest) continue;
            // A fresher partition missing data_2 is an incomplete update,
            // not evidence that a previous partition is the current one.
            if (stamp > best) { best = stamp; winner = bytes is > 0 and <= MaxDataBytes ? i : null; }
            else if (stamp == best) winner = null;
        }
        return winner;
        static bool Number(string field, out long n) =>
            long.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }
}
