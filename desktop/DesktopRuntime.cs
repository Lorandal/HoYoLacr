using System;
using System.IO;
using Microsoft.Win32;

namespace Lacr
{
    internal static class DesktopRuntime
    {
        internal static string SystemRoot()
        {
            using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = registry.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
            {
                var location = key == null ? null : key.GetValue("InstallLocation") as string;
                if (location != null && location.Length > 0) return location;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        }

        private static bool Contains(string path, int major, int patch, string library, bool newer)
        {
            if (!Directory.Exists(path)) return false;
            foreach (var dir in Directory.GetDirectories(path))
            {
                var v = default(Version);
                if (Version.TryParse(Path.GetFileName(dir), out v) && v.Build >= 0 &&
                    (newer ? v.Major >= major : v.Major == major && v.Minor == 0 && v.Build >= patch) &&
                    File.Exists(Path.Combine(dir, library))) return true;
            }
            return false;
        }

        internal static bool HasDesktop(string root, int major)
        {
            string desktop = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(desktop) || !Contains(Path.Combine(root,"host","fxr"),major,0,"hostfxr.dll",true))
                return false;
            foreach (var dir in Directory.GetDirectories(desktop, major + ".0.*"))
            {
                var v = default(Version);
                if (Version.TryParse(Path.GetFileName(dir), out v) && v.Major == major && v.Minor == 0 && v.Build >= 0 &&
                    File.Exists(Path.Combine(dir,"PresentationFramework.dll")) &&
                    File.Exists(Path.Combine(dir,"PresentationCore.dll")) &&
                    Contains(Path.Combine(root,"shared","Microsoft.NETCore.App"),major,v.Build,"coreclr.dll",false))
                    return true;
            }
            return false;
        }
    }
}
