using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Lacr;

internal interface IProgramStarter
{
    int Start(ProcessStartInfo request);
}

internal sealed class WindowsProgramStarter : IProgramStarter
{
    public int Start(ProcessStartInfo request)
    {
        using var process = Process.Start(request);
        return process?.Id ?? 0;
    }
}

internal static class GameProcesses
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ResourceOwner
    {
        internal uint Pid, StartLow, StartHigh;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string Service;
        internal uint Type, Status, SessionId, Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, uint flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[] files,
        uint appCount, IntPtr apps, uint serviceCount, IntPtr services);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint required, ref uint count,
        [In, Out] ResourceOwner[]? owners, ref uint reason);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder buffer, ref int count);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint status);

    // A null path is conclusive only for a process known to have exited or
    // our own launcher. Access denied must never count as observing an exit.
    private static bool TryProcessPath(uint pid, out string? path)
    {
        path=null;
        if (pid == Environment.ProcessId) return true;
        if (pid == 0) return false;
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid) return Marshal.GetLastWin32Error() == 87; // PID no longer exists.
        if (!GetExitCodeProcess(process, out uint status)) return false;
        if (status != 259) return true;
        var buf = new StringBuilder(1024);
        int len = buf.Capacity;
        if (!QueryFullProcessImageName(process, 0, buf, ref len) || len == 0) return false;
        path=buf.ToString();
        return true;
    }

    internal static bool Alive(int pid, string file) =>
        pid > 0 && TryProcessPath((uint)pid,out var path) && string.Equals(path, file, StringComparison.OrdinalIgnoreCase);

    // Positive PID = verified owner, zero = confirmed idle, null = incomplete observation.
    internal static int? Probe(string file, int previous)
    {
        bool known=true;
        if (previous > 0)
        {
            known=TryProcessPath((uint)previous,out var path);
            if (known && string.Equals(path,file,StringComparison.OrdinalIgnoreCase)) return previous;
        }
        var owners=FindCore([file],out bool complete);
        if (owners.TryGetValue(file,out int pid)) return pid;
        return known && complete ? 0 : null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    private static bool OwnsWindow(int pid, string file, nint window) =>
        window != 0 && IsWindowVisible(window) && GetWindowThreadProcessId(window, out uint owner) != 0 &&
        owner == (uint)pid && Alive(pid, file);

    // Only the verified game's own visible main window; never match by title.
    internal static bool TryFocus(int pid, string file)
    {
        if (pid <= 0 || pid == Environment.ProcessId || !Alive(pid, file)) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            nint window = process.MainWindowHandle;
            return ActivateWindow(() => OwnsWindow(pid, file, window), () => IsIconic(window),
                () => ShowWindowAsync(window, 9 /* SW_RESTORE */), () => SetForegroundWindow(window));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool ActivateWindow(Func<bool> owned, Func<bool> minimized, Func<bool> restore, Func<bool> activate)
    {
        if (!owned()) return false;
        if (minimized() && (!owned() || !restore())) return false;
        return owned() && activate();
    }

    internal static bool TryRequestClose(Product game, int pid, string file, CancellationToken token)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return false;
        try
        {
            using var owner = OpenProcess(0x1000, false, (uint)pid);
            if (owner.IsInvalid || !Alive(pid, file)) return false;
            using var process = Process.GetProcessById(pid);
            nint window = process.MainWindowHandle;
            if (!OwnsWindow(pid, file, window)) return false;

            // Names can veto an ambiguous action, never choose the target. Include
            // alternate executable names from other regions of the same title.
            var candidates = new List<int>();
            foreach (var exe in Product.Catalog.Where(p => p.Key == game.Key).Select(p => p.Exe)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var instances = Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(exe));
                try { candidates.AddRange(instances.Select(p => p.Id)); }
                finally { foreach (var instance in instances) instance.Dispose(); }
            }
            return RequestCloseWindow(pid, candidates,
                () => GetExitCodeProcess(owner, out uint status) && status == 259 &&
                    IsWindowEnabled(window) && OwnsWindow(pid, file, window) && !token.IsCancellationRequested,
                () => PostMessageW(window, 0x0010 /* WM_CLOSE */, 0, 0));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool RequestCloseWindow(int pid, IReadOnlyList<int> candidates, Func<bool> verified, Func<bool> send) =>
        candidates.Count == 1 && candidates[0] == pid && verified() && send();

    internal static Dictionary<string, int> Find(params string[] paths) => FindCore(paths,out _);

    private static Dictionary<string, int> FindCore(string[] paths, out bool complete)
    {
        complete=false;
        var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (paths.Length == 0) return found;
        try
        {
            if (RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return found;
            try
            {
                if (RmRegisterResources(session, (uint)paths.Length, paths, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0)
                    return found;
                uint count = 0, reason = 0;
                int status=RmGetList(session, out uint needed, ref count, null, ref reason);
                if (status==0)
                {
                    complete=needed==0 && count==0;
                    return found;
                }
                if (status!=234 || needed is 0 or >128) return found;
                var owners = new ResourceOwner[needed + 4];
                count = (uint)owners.Length;
                if (RmGetList(session, out _, ref count, owners, ref reason) != 0 || count>owners.Length) return found;
                bool resolved=true;
                for (int i = 0; i < count; i++)
                {
                    uint pid = owners[i].Pid;
                    if (!TryProcessPath(pid,out string? file)) { resolved=false; continue; }
                    if (file != null && paths.Contains(file, StringComparer.OrdinalIgnoreCase)) found[file] = (int)pid;
                }
                complete=resolved;
            }
            finally { RmEndSession(session); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
        {
            complete=false;
        }
        return found;
    }
}
