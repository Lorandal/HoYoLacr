// The wizard uses inbox .NET Framework. No WebView2, .NET 10, or network needed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Xml.Linq;
using Forms = System.Windows.Forms;

internal sealed class Wizard
{
    private const string InstallFolder = "HoYoLacr";
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private readonly Window window;
    private readonly TextBox location;
    private readonly Button primary;
    private readonly bool remove, upgrade, fonts, automatic;
    private readonly Version target;
    private readonly string packageDigest;
    private readonly DispatcherTimer detect = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
    private string recovery;
    private readonly Process parent;
    private bool busy, done, failed, consent, downloading, stopping;
    private int exitCode;
    private string stage;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--verify-install")
        {
            // The worker repeats identification after prerequisites and immediately before replacement.
            try
            {
                string proof;
                if (Inspect(args[4], new Version(args[1]), args[2], args[3] == "fonts", out proof) == null &&
                    proof != null && proof == File.ReadAllText(Local("recovery"), Encoding.Unicode)) return 0;
            }
            catch (Exception) { }
            return 1;
        }
        try
        {
            var wizard = new Wizard(args);
            wizard.window.ShowDialog();
            return wizard.exitCode;
        }
        catch (Exception)
        {
            MessageBox.Show("无法打开安装向导。请检查临时目录权限和 Windows 的 .NET Framework 组件后重试。", "HOYO LACR+");
            return 1;
        }
    }

    private static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
    private static string Local(string name) { return Path.Combine(Root, name); }
    private T Get<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
    private void Label(string name, string text) { Get<TextBlock>(name).Text = text; }
    private void Show(string name, bool visible) { Get<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }

    private Wizard(string[] args)
    {
        parent = Process.GetProcessById(int.Parse(args[0], CultureInfo.InvariantCulture));
        remove = args[1] == "remove";
        automatic = args[1] == "auto";
        upgrade = automatic || args[1] == "upgrade";
        fonts = args[2] == "fonts";
        Version.TryParse(Regex.Replace(args[3], @"^(?:Beta|Dev)\.|_.*$", ""), out target);
        packageDigest = args.Length > 6 ? args[6] : "";
        using (var xml = Resource("Wizard.xaml")) window = (Window)XamlReader.Load(xml);
        window.Title = remove ? "HOYO LACR+ 卸载" : "HOYO LACR+ 安装";
        window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width);
        Get<ScrollViewer>("Scroll").MaxHeight = Math.Max(110, SystemParameters.WorkArea.Height - 200);
        DrawLogo();
        Get<Grid>("TitleBar").MouseLeftButtonDown += delegate { if (Mouse.LeftButton == MouseButtonState.Pressed) window.DragMove(); };
        Get<Button>("Minimize").Click += delegate { window.WindowState = WindowState.Minimized; };
        Get<Button>("Close").Click += delegate { window.Close(); };
        Get<Button>("Cancel").Click += delegate { Cancel(); };
        window.Closing += (s, e) => e.Cancel = busy && !parent.HasExited;
        window.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Cancel(); };
        location = Get<TextBox>("Location");
        location.Text = File.ReadAllText(Local("initial"), Encoding.Unicode);
        ApplyFonts(args.Length >= 6 ? int.Parse(args[5], CultureInfo.InvariantCulture) : -1);
        detect.Tick += delegate { detect.Stop(); DetectFolder(false); };
        location.TextChanged += delegate {
            Show("Error", false);
            Show("Destination", false);
            if (!remove && !upgrade && !busy)
            {
                SetRecovery(null);
                detect.Stop();
                detect.Start();
            }
        };
        location.GotKeyboardFocus += delegate { Get<Border>("Field").BorderBrush = Brushes.RoyalBlue; };
        location.LostKeyboardFocus += delegate { Get<Border>("Field").BorderBrush = Brushes.Transparent; };
        Get<Button>("Browse").Click += Browse;
        primary = Get<Button>("Primary");
        primary.Click += Confirm;
        primary.IsDefault = !remove;
        Label("Version", args[3] + (remove ? "" : fonts ? "   ·   内置字库版" : "   ·   标准版"));
        Show("Details", !remove);
        Get<Button>("Details").Click += delegate {
            bool open = Get<TextBlock>("Notice").Visibility != Visibility.Visible;
            Show("Notice", open);
            Get<Button>("Details").Content = open ? "收起" : "字体许可";
            if (open) Get<TextBlock>("Notice").BringIntoView();
        };
        if (!remove) Label("Space", "约 " + Math.Ceiling(double.Parse(args[4], CultureInfo.InvariantCulture) / 1024) + " MB");
        Label("PathLabel", remove ? "卸载位置" : upgrade ? "当前安装位置" : "安装位置");
        Ready();
        if (!remove && !upgrade) detect.Start();
        if (automatic) Confirm(null, null);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        timer.Tick += delegate { Poll(); };
        timer.Start();
        window.Closed += delegate { detect.Stop(); timer.Stop(); parent.Dispose(); };
    }

    // Copy only verified font bytes into the private wizard directory. WPF
    // must not keep the installed fonts or executable open during replacement.
    private static bool Face(string name, int length, string sha, string source, int offset)
    {
        try
        {
            string target = Local(name);
            if (!Path.IsPathRooted(source) || source.StartsWith(@"\\") || source.Length < 3 ||
                source[1] != ':' || new DriveInfo(source.Substring(0,3)).DriveType != DriveType.Fixed) return false;
            for (var dir = new FileInfo(source).Directory; dir != null; dir = dir.Parent)
                if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) return false;
            byte[] bytes;
            using (var input = File.OpenRead(source))
            {
                if (offset < 0 || input.Length < (long)offset + length || (offset == 0 && input.Length != length)) return false;
                input.Position = offset;
                using (var reader = new BinaryReader(input)) bytes = reader.ReadBytes(length);
            }
            using (var hash = SHA256.Create())
                if (BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "") != sha) return false;
            if (!String.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                    output.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch (Exception e)
        {
            if (e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
                e is NotSupportedException || e is System.Security.SecurityException) return false;
            throw;
        }
    }

    private string ChineseFace(string name, string family, int length, string sha)
    {
        const string id = "95a7109766bd0ff9b8838137b914e308e6c5d0f3f2633abd1f6b298c2d3ad9a6";
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HOYO LACR+", "Resources", id, name);
        if (Face(name, length, sha, Local(name), 0) ||
            (remove || upgrade) && Face(name, length, sha, Path.Combine(location.Text, "Fonts", name), 0) ||
            Face(name, length, sha, cache, 0)) return Family(name, family);
        return "";
    }

    private static string Family(string name, string family)
    {
        return new Uri(Local(name)).AbsoluteUri.Replace(",", "%2C") + "#" + family + ", ";
    }

    private void ApplyFonts(int offset)
    {
        const string sha = "ABC7174FFE07630BB09E4CAF0F8719680C88F76F9E564BB0DE0784C5F7EE2D47";
        string source = remove ? Path.Combine(location.Text, "HOYO LACR+.exe") : Local("font-source.bin");
        bool inter = Face("InterLatin.ttf", 78488, sha, Local("InterLatin.ttf"), 0) ||
            offset >= 0 && Face("InterLatin.ttf", 78488, sha, source, offset);
        string faces = inter ? Family("InterLatin.ttf", "Inter") : "Inter, ";
        faces += ChineseFace("MiSansVF.ttf", "MiSans VF", 20093424,
            "0DDEF90648998900175CFDCA9A6F087A2544C182F130B0AD4F7E94A03A115E79");
        faces += ChineseFace("MiSansL3.otf", "MiSans L3", 14730752,
            "4C4D71526D260D13525F141F2333025C6C77368F598841E110E25C2CAE02B29A");
        window.FontFamily = new FontFamily(faces + "MiSans, Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
        System.Windows.Documents.Typography.SetNumeralAlignment(window, FontNumeralAlignment.Proportional);
    }

    // Draw the launcher's original vector artwork at the current display scale.
    private void DrawLogo()
    {
        XDocument svg;
        using (var data = Resource("brand.svg")) svg = XDocument.Load(data);
        XNamespace ns = svg.Root.Name.Namespace;
        foreach (var node in svg.Root.Elements(ns + "path"))
        {
            var path = new System.Windows.Shapes.Path { Data = Geometry.Parse((string)node.Attribute("d")), Fill = Brushes.Black };
            string fill = (string)node.Attribute("fill") ?? "";
            if (fill.StartsWith("url("))
            {
                var gradient = new LinearGradientBrush { StartPoint = new Point(.65, 0), EndPoint = new Point(.31, 1) };
                foreach (var def in svg.Descendants(ns + "linearGradient"))
                    if (fill == "url(#" + (string)def.Attribute("id") + ")")
                        foreach (var stop in def.Elements(ns + "stop"))
                            gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString((string)stop.Attribute("stop-color")), (double?)stop.Attribute("offset") ?? 0d));
                path.Fill = gradient;
            }
            var move = (string)node.Attribute("transform");
            if (move != null)
            {
                var values = move.Substring(10).TrimEnd(')').Split(' ');
                Canvas.SetLeft(path, double.Parse(values[0], CultureInfo.InvariantCulture));
                Canvas.SetTop(path, double.Parse(values[1], CultureInfo.InvariantCulture));
            }
            Get<Canvas>("Logo").Children.Add(path);
        }
    }

    private void Ready()
    {
        busy = false;
        location.IsReadOnly = remove || upgrade;
        Show("Browse", !location.IsReadOnly);
        Show("Primary", true);
        Show("Cancel", true);
        Show("Close", true);
        Show("Track", false);
        primary.Content = remove ? "确认卸载" : upgrade ? "立即更新" : "立即安装";
        Label("Heading", remove ? "卸载 HOYO LACR+" : upgrade ? "更新 HOYO LACR+" : "安装 HOYO LACR+");
        Show("Summary", remove);
        Label("Summary", "仅移除启动器和快捷方式，保留游戏、账号资料、设置和抽卡记录。");
        Label("Notice",
            (fonts ? "已内置 MiSans 字库，许可见安装目录下的 Fonts 文件夹。" : "如电脑缺少 MiSans 字体或字重不全，首次启动时会自动下载字库（约 26 MB）。字体许可详见「关于启动器」。") +
            "\n使用字体须遵守《MiSans 字体知识产权许可协议》。");
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        using (var dialog = new Forms.FolderBrowserDialog { Description = "选择 HOYO LACR+ 安装位置", ShowNewFolderButton = true })
        {
            string start = location.Text.Trim();
            if (CheckPath(start) == null)
            {
                while (!Directory.Exists(start) && start.Length > 3) start = Path.GetDirectoryName(start);
                dialog.SelectedPath = start;
            }
            if (dialog.ShowDialog(new Owner(window)) != Forms.DialogResult.OK) return;
            location.Text = dialog.SelectedPath;
            DetectFolder(false, true);
            location.CaretIndex = location.Text.Length;
            location.ScrollToEnd();
        }
    }

    private sealed class Owner : Forms.IWin32Window
    {
        public IntPtr Handle { get; private set; }
        public Owner(Window window) { Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle; }
    }

    private void Error(string message)
    {
        Label("Error", message);
        Show("Error", true);
        location.Focus();
        location.SelectAll();
        Get<TextBlock>("Error").BringIntoView();
    }

    // Exact installed binaries only. The portable build uses the same name, version and
    // signing identity. Columns are the signed shared app and both original uninstallers.
    private static readonly Dictionary<string, string[]> Releases = new Dictionary<string, string[]> {
        { "0.5.0.50", new[] { "BCD757A6C3F04AD0B723513C5D405D6C8AEE02151ADC31BDC33E0FB3A5C39767",
            "339D823FF624FCAD176EBCA6FD9878C07C50A4035C1B6AC38A291EC10C1F005B",
            "3EB2469CA09D5296F67253264DD381D3AACADC4323293C7C06C8D55895D3BFB6" } },
        { "0.5.0.51", new[] { "284B91F07366F5E501B191DCC414264C076A6DEDFE7984AD121881ED0D5EE811",
            "766DF0B3E43F4F7748EE8BA910417A0A72C5D3DA8BDB808439FC5C37CEA6029F",
            "AA304B32BE41678F6D9CC999150EAC7FD17A355E042D5FE7A65057CA6FF8F5E3" } },
        { "0.5.0.52", new[] { "8A135D762D1675EA68F69F11C197A06F8832AC9161B492DECDDA4573F6FA89A9",
            "8C3BD183676DF454804E4E3AD615C032334D7B88BCBC250DDC6480F6AEB9AFDF",
            "27D4EB61488EFC78840B876F8C8DB321CE00FEF61B32A8F2543910B6DC969115" } },
        { "0.5.0.53", new[] { "E719E96362E7D2CCC844DE3AE9580CAAB82ABAB3A81C6AB9F2DEB3E570FD7F97",
            "C12FA131A6CB6BE9D798FFFDA485DA614697B8398AC45CC4514C5C8744739FE2",
            "312654752FDC9145348F913271C473355894B2F32B5CE781D24C2C80D033386E" } },
        { "0.5.0.54", new[] { "0DEEA99C7BF8323E51ED1E05DEB9A6E55DA1445DD0B3643BB174172D2E9945D8",
            "F244118DDF93B6B5C8E6D35105108C4A23D4BFEA1F0B7EC3CA80734F3B6E123B",
            "4AA8F1E6B2C3351F4284C00EEC77B061D7DB89698D349F513D9B4CFB723ABFB0" } },
        { "0.5.0.55", new[] { "E4F6D24B7297331385773B34C77E591FE8D21AD19155E9910DF09C697158A08C",
            "C8EBAC6F5519CDCF763B85AB584BEA4D229CDA9EE1B3BDF801732E29FAF5577D",
            "94B7F457A79D8909AB3F5550CFADBDEF6AF263E7FE346A44F9F19A4DEBC87269" } },
        { "0.5.0.56", new[] { "58C80A6AF1B947E1AECD4377A3E0B7A2F542A6DE252BF4499FFECED23C045197",
            "92F35A011F12A5A2CBF13D049CBC3C6906ED490EEDE6C3F34692781CDEA5674C",
            "63542CB942A0A951437BC2B6CBB8937FE254F518CDA01DDE7C1F1701E5FD9DF2" } },
        { "0.5.0.57", new[] { "1639E25FC7E0C9B201787E9E35A8CB0E00143D19F9D929641586C78B318E2CF2",
            "724A884DD3F627ACC60C5A4168FE8BD12400A9E31C2FB507696DEC82AAF71C6B",
            "B7735ABD30273E1E9797020ED5D774C44DC7936107CCB77FC706C5E22B65994F" } }
    };

    private static string Hash(Stream input)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }

    private static string FileDigest(string file, long limit)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(file); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException();
        using (var input = File.OpenRead(file))
            return input.Length > limit ? "" : Hash(input);
    }

    private static string Identify(string folder, Version build, string package, out string proof)
    {
        proof = null;
        string app = Path.Combine(folder, "HOYO LACR+.exe");
        string digest = FileDigest(app, 32 * 1024 * 1024);
        string uninstall = FileDigest(Path.Combine(folder, "卸载 HOYO LACR+.exe"), 4 * 1024 * 1024);
        if (digest == null && uninstall == null) return null;
        if (digest == null) return "这里只找到了卸载程序。请选择包含 HOYO LACR+.exe 的原安装目录。";
        string[] known;
        Version installed;
        var info = FileVersionInfo.GetVersionInfo(app);
        installed = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        Releases.TryGetValue(installed.ToString(), out known);
#if INSTALLER_TEST
        using (Stream previous = Resource("previous.exe"))
        using (Stream uninstaller = Resource("previous-uninstaller.exe"))
            if (previous != null && uninstaller != null && installed == new Version(0,5,0,52))
                known = new[] { Hash(previous), Hash(uninstaller), Hash(uninstaller) };
#endif
        bool same = installed == build && digest.Length == 64 && digest == package;
        bool published = known != null && known[0] == digest;
        if (build == null || (!same && !published))
            return "无法确认这里的 HOYO LACR+.exe 是安装版。请选择原安装目录，或换一个空文件夹。";
        if (installed > build) return "这里的启动器版本更高。请使用同版或更新的安装包。";
        if (uninstall != null && !(published && (uninstall == known[1] || uninstall == known[2])) &&
            !(same && uninstall.Length == 64 && uninstall == FileDigest(Local("matching-uninstaller.exe"), 4 * 1024 * 1024)))
            return "原目录里的卸载程序与安装版不符。请先将该文件移出目录，或选择其他位置。";
        proof = folder + "\n" + digest + "\n" + (uninstall ?? "-");
        return null;
    }

    private static string CheckPath(string folder)
    {
        if (folder.Length > 220) return "路径过长，请选择不超过 220 个字符的目录。";
        if (!Regex.IsMatch(folder, @"^[A-Za-z]:\\[^\\]") || folder.Substring(3).Replace("\\", "").IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "请选择本地磁盘中的文件夹，不能直接安装到盘符根目录。";
        try
        {
            if (new DriveInfo(folder.Substring(0, 3)).DriveType != DriveType.Fixed ||
                !string.Equals(Path.GetFullPath(folder), folder, StringComparison.OrdinalIgnoreCase))
                return "请使用完整的本地磁盘路径，避免相对路径或网络磁盘。";
            foreach (var part in folder.Substring(3).Split('\\'))
                if (part.EndsWith(" ") || part.EndsWith(".") || Regex.IsMatch(part, @"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)", RegexOptions.IgnoreCase))
                    return "目录名称无效，请检查文件夹名称及末尾的空格或句点。";
            for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            {
                if (File.Exists(dir.FullName)) return "路径中已有同名文件，请换一个文件夹。";
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) return "不能安装到链接或重定向目录，请选择普通文件夹。";
            }
            return null;
        }
        catch (Exception) { return "无法读取该目录，请检查路径或选择其他文件夹。"; }
    }

    private static bool HasEntry(string file)
    {
        try { File.GetAttributes(file); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    // Only interactive selections are parent directories. The worker always verifies the exact destination.
    private static string ResolveSelection(string input, out string path)
    {
        path = input.Trim();
        if (Regex.IsMatch(path, @"^[A-Za-z]:\\$")) path += InstallFolder;
        else path = path.TrimEnd('\\');
        if (path.EndsWith("\\" + InstallFolder, StringComparison.OrdinalIgnoreCase)) return null;
        string problem = CheckPath(path);
        if (problem != null) return problem;
        try
        {
            // An old install may have any name. Even untrusted leftovers must go through Identify.
            if (!HasEntry(Path.Combine(path, "HOYO LACR+.exe")) && !HasEntry(Path.Combine(path, "卸载 HOYO LACR+.exe")))
                path = Path.Combine(path, InstallFolder);
            return null;
        }
        catch (Exception) { return "无法读取该目录，请检查路径或选择其他文件夹。"; }
    }

    private static string Inspect(string folder, Version build, string package, bool withFonts, out string proof)
    {
        proof = null;
        string problem = CheckPath(folder);
        if (problem != null) return problem;
        try
        {
            problem = Identify(folder, build, package, out proof);
            if (problem != null || !withFonts) return problem;
            var originals = new Dictionary<string, string> {
                { "MiSansVF.ttf", "0DDEF90648998900175CFDCA9A6F087A2544C182F130B0AD4F7E94A03A115E79" },
                { "MiSansL3.otf", "4C4D71526D260D13525F141F2333025C6C77368F598841E110E25C2CAE02B29A" },
                { "MiSans.LICENSE.txt", "84D7059E1B957AFF8C563F732C82D9E8D75DB66131EDBBC8A9AE3513430C1097" }
            };
            string faces = Path.Combine(folder, "Fonts");
            if (File.Exists(faces) || Directory.Exists(faces) && (File.GetAttributes(faces) & FileAttributes.ReparsePoint) != 0)
                return "无法使用这个目录下的 Fonts 文件夹，请选择普通文件夹。";
            foreach (var pair in originals)
            {
                string hash = FileDigest(Path.Combine(faces, pair.Key), 24 * 1024 * 1024);
                if (hash != null && (proof == null || hash != pair.Value))
                    return "Fonts 文件夹里已有其他版本的 " + pair.Key + "，请先移出该文件或更换目录。";
            }
        }
        catch (Exception) { return "无法读取该目录，请检查路径或选择其他文件夹。"; }
        return null;
    }

    private void SetRecovery(string proof)
    {
        recovery = proof;
        primary.Content = proof == null ? "立即安装" : "立即更新";
        Label("Heading", proof == null ? "安装 HOYO LACR+" : "更新 HOYO LACR+");
        Label("PathLabel", proof == null ? "安装位置" : "原安装位置");
    }

    private bool DetectFolder(bool confirm, bool fromPicker = false)
    {
        detect.Stop();
        if (busy || done || failed || upgrade || remove) return false;
        string path, proof = null;
        string error = ResolveSelection(location.Text, out path);
        if (error == null) error = Inspect(path, target, packageDigest, fonts, out proof);
        bool changed = proof != recovery;
        if ((fromPicker || confirm && error == null) && location.Text != path)
        {
            location.Text = path;
            detect.Stop();
        }
        if (error != null)
        {
            SetRecovery(null);
            if (confirm) Error(error);
            else if (fromPicker || path.Length > 3)
            {
                Label("Error", error);
                Show("Error", true);
            }
            return false;
        }
        Show("Error", false);
        SetRecovery(proof);
        // Keep the caret in place while typing and preview only the part of the flow
        // where the field still contains a parent instead of the final path.
        if (location.Text != path)
            Label("Destination", (proof == null ? "将安装到 " : "将在此更新 ") + path);
        Show("Destination", location.Text != path);
        // A fast Enter on a newly chosen folder must not approve an unseen overwrite.
        return !changed;
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (consent) { Answer(true); return; }
        if (busy) return;
        if (done || failed)
        {
            if (done) exitCode = 10 + (Get<CheckBox>("Launch").IsChecked == true ? 1 : 0) + (Get<CheckBox>("Shortcut").IsChecked == true ? 2 : 0);
            window.Close();
            return;
        }
        if (!remove && !upgrade && !DetectFolder(true)) return;
        try
        {
            if (recovery != null) File.WriteAllText(Local("recovery"), recovery, Encoding.Unicode);
            else File.Delete(Local("recovery"));
            File.WriteAllText(Local("selected.tmp"), location.Text, new UnicodeEncoding(false, false));
            File.Move(Local("selected.tmp"), Local("selected"));
        }
        catch (Exception) { Error("无法保存选择，请检查临时目录权限后重试。"); return; }
        busy = true;
        location.IsReadOnly = true;
        Show("Browse", false);
        Show("Primary", false);
        Show("Cancel", false);
        Show("Close", false);
        Show("Error", false);
        Show("FolderHeading", false);
        Show("FolderEdit", false);
        Show("StageInfo", true);
        Show("Track", true);
        Label("Heading", ProgressTitle);
        Label("Step", "检查安装位置");
        Show("Summary", false);
        Show("Notice", false);
        Show("Details", false);
        SetProgress(.08);
    }

    private string ProgressTitle { get { return remove ? "正在卸载" : upgrade || recovery != null ? "正在更新" : "正在安装"; } }

    private void Answer(bool yes)
    {
        try
        {
            File.WriteAllText(Local("runtime-answer.tmp"), yes ? "yes" : "no", Encoding.Unicode);
            File.Move(Local("runtime-answer.tmp"), Local("runtime-answer"));
        }
        catch (IOException) { Error("无法保存选择，请检查临时文件夹的权限。"); return; }
        consent = false;
        Show("Error", false);
        Show("Primary", false);
        Show("Cancel", false);
        Show("Track", true);
        Label("Heading", ProgressTitle);
        Label("Step", yes ? "准备安装组件" : "正在取消");
    }

    private void Cancel()
    {
        if (consent) { Answer(false); return; }
        if (!busy) { window.Close(); return; }
        if (!downloading || stopping) return;
        try { File.WriteAllText(Local("runtime-cancel"), "cancel"); }
        catch (IOException) { Error("无法取消下载，请检查临时文件夹的权限。"); return; }
        stopping = true;
        Show("Cancel", false);
        Label("Step", "正在取消下载");
    }

    private void SetProgress(double ratio)
    {
        var track = Get<Border>("Track");
        Get<Border>("Fill").BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(
            (track.ActualWidth > 0 ? track.ActualWidth : window.Width - 120) * ratio,
            TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase() });
    }

    private void Poll()
    {
        if (parent.HasExited) { busy = false; window.Close(); return; }
        if (!busy) return;
        string next;
        try
        {
            using (var data = new FileStream(Local("stage"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(data, Encoding.Unicode)) next = reader.ReadToEnd();
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        if (next == stage || next.Length == 0) return;
        stage = next;
        downloading = stage.StartsWith("download:", StringComparison.Ordinal);
        if (downloading)
        {
            if (stopping) return;
            string[] parts = stage.Split(':');
            long bytes, total;
            if (parts.Length != 3 || !long.TryParse(parts[1], out bytes) || !long.TryParse(parts[2], out total)) return;
            Show("Cancel", true);
            Get<Button>("Cancel").Content = "取消下载";
            Label("Step", "下载 .NET 10 桌面运行时");
            Label("Transfer", total > 0 ? string.Format("{0:0.0} / {1:0.0} MB", bytes / 1048576d, total / 1048576d)
                                        : string.Format("{0:0.0} MB", bytes / 1048576d));
            SetProgress(total > 0 ? Math.Min(1, (double)bytes / total) : .1);
            return;
        }
        Show("Cancel", false);
        Label("Transfer", "");
        Label("Heading", ProgressTitle);
        switch (stage)
        {
            case "need1": case "need2": case "need3":
                consent = true;
                stopping = false;
                string names = stage == "need1" ? ".NET 10 桌面运行时" : stage == "need2" ? "Microsoft Edge WebView2" :
                    ".NET 10 桌面运行时和 Microsoft Edge WebView2";
                Label("Heading", "需要安装运行组件");
                Label("Step", "启动器需要 " + names + "。是否从微软下载并安装？");
                Show("Track", false);
                primary.Content = "下载并安装";
                primary.IsDefault = false;
                Get<Button>("Cancel").Content = "取消";
                Show("Primary", true);
                Show("Cancel", true);
                Get<Button>("Cancel").Focus();
                return;
            case "wait": Label("Step", "等待启动器退出"); SetProgress(.12); return;
            case "check": Label("Step", "检查运行环境"); SetProgress(.20); return;
            case "verify": Label("Step", "校验下载文件"); SetProgress(1); return;
            case "desktop": Label("Step", "安装 .NET 10 桌面运行时"); SetProgress(.28); return;
            case "webview": Label("Step", "安装 Microsoft Edge WebView2"); SetProgress(.35); return;
            case "fonts": Label("Step", "安装 MiSans 字库"); SetProgress(.45); return;
            case "files": Label("Step", remove ? "移除启动器文件" : "写入启动器文件"); SetProgress(.68); return;
            case "links": Label("Step", remove ? "清理快捷方式" : "保存安装信息"); SetProgress(.91); return;
            case "cancelled": busy = false; window.Close(); return;
            case "done": done = true; break;
            case "wrong-location":
            case "failed": failed = true; break;
            default: return;
        }
        busy = false;
        consent = false;
        if (automatic && done) { window.Close(); return; }
        Show("StageInfo", false);
        Show("FolderHeading", true);
        Show("FolderEdit", true);
        Show("Track", false);
        Show("Primary", true);
        Show("Close", true);
        Show("Options", done && !remove);
        Show("Space", false);
        primary.Content = done ? "完成" : "关闭";
        primary.IsDefault = true;
        Label("Heading", failed ? (remove ? "卸载未完成" : upgrade || recovery != null ? "更新未完成" : "安装未完成") :
            remove ? "卸载完成" : upgrade || recovery != null ? "更新完成" : "安装完成");
        Show("Summary", next == "wrong-location");
        Label("Summary", "卸载程序所在的目录与安装记录不符，未删除任何文件。请从 Windows 设置的“已安装的应用”中卸载。");
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        primary.Focus();
    }
}
