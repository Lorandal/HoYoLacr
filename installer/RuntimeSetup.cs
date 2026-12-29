using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static class RuntimeSetup
{
    private const string Release = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe";
    private const string Digest = "1e4789b5cae57483bf4f2f1e8fe7580e0fec466fb440eefd39230765b2eed77f32bcbe661ca3bc68450446ffb082798c3e628a0388f53096a738a464bf13d58d";
    private const string Edge = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private static Process wizard;
    private const long Limit = 100L * 1024 * 1024;
    private static string Relative(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name); }

    private static bool HasWebView()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            using (var registry = RegistryKey.OpenBaseKey(hive, RegistryView.Registry32))
            using (var key = registry.OpenSubKey(Edge))
            {
                Version v;
                if (key != null && Version.TryParse(key.GetValue("pv") as string, out v) && v.Major > 0) return true;
            }
        }
        return false;
    }

    private static bool HasDesktop()
    {
        return Lacr.DesktopRuntime.HasDesktop(Lacr.DesktopRuntime.SystemRoot(), 10);
    }

    private static int Missing()
    {
        return (HasDesktop() ? 0 : 1) | (HasWebView() ? 0 : 2);
    }

    private static int Run(string file, string arguments)
    {
        using (var child = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true }))
        {
            if (child == null) return 1;
            child.WaitForExit();
            return child.ExitCode;
        }
    }

    private static bool Matches(string file)
    {
        using (var sha = SHA512.Create())
        using (var stream = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").Equals(Digest, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Cancelled()
    {
        return wizard.HasExited || File.Exists(Relative("runtime-cancel"));
    }

    private static void Stage(string value)
    {
        string path = Relative("stage");
        for (int i = 0; ; i++)
        {
            if (Cancelled()) throw new OperationCanceledException();
            try
            {
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, Encoding.Unicode)) writer.Write(value);
                return;
            }
            catch (IOException)
            {
                if (i >= 20) throw;
                Thread.Sleep(25);
            }
        }
    }

    private static bool Confirm(int need)
    {
        string answer = Relative("runtime-answer");
        File.Delete(answer);
        File.Delete(Relative("runtime-cancel"));
        Stage("need" + need.ToString(CultureInfo.InvariantCulture));
        while (!Cancelled())
        {
            if (File.Exists(answer))
            {
                try
                {
                    string result = File.ReadAllText(answer, Encoding.Unicode);
                    if (result.Length > 0) return result == "yes" && !Cancelled();
                }
                catch (IOException) { /* The wizard may still be writing. */ }
            }
            Thread.Sleep(60);
        }
        return false;
    }

    private static void Progress(long bytes, long total)
    {
        Stage(String.Format(CultureInfo.InvariantCulture, "download:{0}:{1}", bytes, total));
    }

    private static void CopyDownload(Stream input, Stream output, long total)
    {
        if (total > Limit || total == 0) throw new InvalidDataException();
        var clock = Stopwatch.StartNew();
        byte[] buffer = new byte[65536];
        long written = 0;
        Progress(0, total);
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (Cancelled()) throw new OperationCanceledException();
            written += n;
            if (written > Limit || total >= 0 && written > total) throw new InvalidDataException();
            output.Write(buffer, 0, n);
            if (clock.ElapsedMilliseconds >= 150)
            {
                Progress(written, total);
                clock.Restart();
            }
        }
        if (written == 0 || total >= 0 && written != total) throw new InvalidDataException();
        Progress(written, total);
    }

    private static Timer WatchDownload(Action abort)
    {
        return new Timer(delegate
        {
            bool stop;
            try { stop = Cancelled(); }
            catch (InvalidOperationException) { stop = true; }
            if (stop) abort();
        }, null, 0, 100);
    }

    private static int GetDesktop(string file)
    {
        try
        {
            Progress(0, -1);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(Release);
            // Abort both a pending connection and an active response read.
            using (var watch = WatchDownload(request.Abort))
            using (var response = request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
                CopyDownload(input, output, response.ContentLength);
            Stage("verify");
            if (!Matches(file)) throw new InvalidDataException();
            return Cancelled() ? 5 : 0;
        }
        catch (Exception) { return Cancelled() ? 5 : 1; }
    }

    private static int InstallDesktop()
    {
        string file = Relative("WindowsDesktop-x64.exe");
        int download = GetDesktop(file);
        if (download != 0) return download;
        Stage("desktop");
        int result = Run(file, "/install /quiet /norestart");
        if (result == 3010 || result == 1641) return 6;
        return result == 1602 ? 5 : 0;
    }

    private static int InstallWebView()
    {
        Stage("webview");
        int result = Run(Relative("MicrosoftEdgeWebview2Setup.exe"), "/silent /install");
        if (result == 3010 || result == 1641) return 6;
        return result == 1602 ? 5 : 0;
    }

    internal static int Ensure(Func<int> missing, Func<int, bool> confirm, Func<int> desktop, Func<int> webview)
    {
        int need = missing();
        if (need == 0) return 0;
        if (!confirm(need)) return 5;
        if ((need & 1) != 0)
        {
            int result = desktop();
            if (result != 0) return result;
            if ((missing() & 1) != 0) return 1;
        }
        if ((need & 2) != 0 && (missing() & 2) != 0)
        {
            int result = webview();
            if (result != 0) return result;
        }
        return missing();
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--verify") return Matches(args[1]) ? 0 : 4;
            if (args.Length == 1 && args[0] == "--check") return Missing();
            int id;
            if (args.Length != 2 || args[0] != "--install" ||
                !Int32.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0)
                return 4;
            using (wizard = Process.GetProcessById(id))
            {
                if (wizard.HasExited) return 5;
                if (!String.Equals(wizard.MainModule.FileName, Relative("Wizard.exe"), StringComparison.OrdinalIgnoreCase))
                    return 4;
                return Ensure(Missing, Confirm, InstallDesktop, InstallWebView);
            }
        }
        catch (OperationCanceledException) { return 5; }
        catch (System.ComponentModel.Win32Exception ex) { return ex.NativeErrorCode == 1223 ? 5 : 4; }
        catch (Exception) { return 4; }
    }
}
