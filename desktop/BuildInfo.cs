using System.Net;
using System.Reflection;

namespace Lacr;

internal static class BuildInfo
{
    private static readonly Assembly Current=typeof(BuildInfo).Assembly;
    internal static readonly string Version=Current.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Current.GetName().Version!.ToString();
    private static string Read(string key)=>Current.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a=>a.Key==key)?.Value??"";
    private static readonly string SourceHash=Read("SourceSha256");
    private static readonly string Short=SourceHash.Length==64?SourceHash[..7].ToUpperInvariant():"";
    private static readonly string Time=Read("BuildTimeCN");
    private static string ProjectLicense()
    {
        using var reader = new System.IO.StreamReader(Current.GetManifestResourceStream("app.license")!);
        return reader.ReadToEnd();
    }
    private static readonly string Licenses = ProjectLicense() + "\n\n" + FrameTool.Licenses() +
        "\nQRCoder 1.10.0\nhttps://github.com/Shane32/QRCoder\n" +
        System.Text.Encoding.UTF8.GetString(ComponentFile.Resource("QRCoder.LICENSE.txt")) + "\n" +
        "\nInter · Latin subset (optical size 14, variable weight)\nhttps://fonts.google.com/specimen/Inter\n" +
        System.Text.Encoding.UTF8.GetString(ComponentFile.Resource("Inter.LICENSE.txt")) + "\n" +
        "\nMiSans VF\nCopyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.\n" +
        "MiSans L3 · Regular\nCopyright (c)  2020-2023  Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.\n" +
        "https://hyperos.mi.com/font/download\n" +
        System.Text.Encoding.UTF8.GetString(ComponentFile.Resource("MiSans.LICENSE.txt")) + "\n" +
        "\nMicrosoft Edge WebView2 SDK 1.0.4402.50\n" +
        System.Text.Encoding.UTF8.GetString(ComponentFile.Resource("WebView2.LICENSE.txt")) + "\n";
    internal static string Meta=>$"<meta name=\"lacr-build\" content=\"{WebUtility.HtmlEncode(Version)}\" " +
        $"data-hash=\"{WebUtility.HtmlEncode(Short)}\" data-time=\"{WebUtility.HtmlEncode(Time)}\" " +
        $"data-licenses=\"{WebUtility.HtmlEncode(Licenses)}\">";
}
