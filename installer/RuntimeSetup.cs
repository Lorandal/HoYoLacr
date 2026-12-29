using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class RuntimeSetup
{
    private const string Release = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe";
    private const string Digest = "1e4789b5cae57483bf4f2f1e8fe7580e0fec466fb440eefd39230765b2eed77f32bcbe661ca3bc68450446ffb082798c3e628a0388f53096a738a464bf13d58d";
    private const string Edge = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private const string Title = "HOYO LACR+ 安装";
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

    private static async Task Download(string file, ProgressBar bar, Label status, WebClient client)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        client.DownloadProgressChanged += delegate(object sender, DownloadProgressChangedEventArgs e)
        {
            if (e.BytesReceived > 100 * 1024 * 1024) client.CancelAsync();
            bar.Value = Math.Min(100, Math.Max(0, e.ProgressPercentage));
            status.Text = String.Format("正在从微软下载 .NET 10 桌面运行时   {0:0.0} MB", e.BytesReceived / 1048576d);
        };
        await client.DownloadFileTaskAsync(new Uri(Release), file);
        status.Text = "正在核对微软发布的安装文件…";
        if (!Matches(file)) throw new InvalidDataException();
    }

    private static int GetDesktop(string file)
    {
        bool ok = false, cancelled = false;
        using (var client = new WebClient())
        using (var dialog = new Form { Text = Title, ClientSize = new Size(406, 132), StartPosition = FormStartPosition.CenterScreen,
            Font = SystemFonts.MessageBoxFont, AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) })
        {
            var label = new Label { Text = "正在连接微软下载服务…", Left = 20, Top = 20, AutoSize = true };
            var bar = new ProgressBar { Left = 20, Top = 53, Width = 366, Height = 12 };
            var cancel = new Button { Text = "取消", Left = 305, Top = 84, Width = 81, Height = 28 };
            dialog.Controls.AddRange(new Control[] { label, bar, cancel });
            cancel.Click += delegate { cancelled = true; cancel.Enabled = false; client.CancelAsync(); };
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (client.IsBusy) { cancelled = true; args.Cancel = true; client.CancelAsync(); }
            };
            dialog.Shown += async delegate
            {
                try { await Download(file, bar, label, client); ok = true; }
                catch (Exception) { ok = false; }
                finally { dialog.Close(); }
            };
            dialog.ShowDialog();
        }
        return cancelled ? 5 : ok ? 0 : 1;
    }

    private static bool Confirm(int need)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string names = (need == 1 ? ".NET 10 桌面运行时（x64）" : need == 2 ? "Microsoft Edge WebView2 运行时"
            : ".NET 10 桌面运行时（x64）和 Microsoft Edge WebView2 运行时");
        return MessageBox.Show("还需要安装" + names + "。\r\n\r\n现在从微软下载并安装吗？可能会弹出 Windows 权限确认。", Title,
            MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
    }

    private static int InstallDesktop()
    {
        string file = Relative("WindowsDesktop-x64.exe");
        int download = GetDesktop(file);
        if (download != 0) return download;
        int result = Run(file, "/install /passive /norestart");
        if (result == 3010 || result == 1641) return 6;
        return result == 1602 ? 5 : 0;
    }

    private static int InstallWebView()
    {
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
            if (args.Length != 1 || args[0] != "--install") return Missing();
            return Ensure(Missing, Confirm, InstallDesktop, InstallWebView);
        }
        catch (System.ComponentModel.Win32Exception ex) { return ex.NativeErrorCode == 1223 ? 5 : 4; }
        catch (Exception) { return 4; }
    }
}
