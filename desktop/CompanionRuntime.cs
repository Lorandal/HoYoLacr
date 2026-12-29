using System.IO;

namespace Lacr;

internal static class CompanionRuntime
{
    // Shell-launched companions inherit our environment. A build-only SDK
    // can hide installed .NET 8 from an x64 apphost. Run once before WPF
    // starts any workers, never change machine or user settings.
    internal static void IsolateBuildSdk()
    {
        try
        {
            var arch = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64");
            var sdk = string.IsNullOrEmpty(arch) ? Environment.GetEnvironmentVariable("DOTNET_ROOT") : arch;
            if (string.IsNullOrEmpty(sdk) || sdk.Length < 3 || sdk[1] != ':' || sdk[2] != '\\') return;
            string system = DesktopRuntime.SystemRoot();
            if (string.Equals(system.TrimEnd('\\'), sdk.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(Path.Combine(sdk, "sdk")) || !DesktopRuntime.HasDesktop(sdk, 10) ||
                DesktopRuntime.HasDesktop(sdk, 8) || !DesktopRuntime.HasDesktop(system, 8)) return;
            // Preserve a deliberately configured persistent runtime location.
            string name = string.IsNullOrEmpty(arch) ? "DOTNET_ROOT" : "DOTNET_ROOT_X64";
            foreach (var scope in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                if (string.Equals(sdk, Environment.GetEnvironmentVariable(name, scope), StringComparison.OrdinalIgnoreCase)) return;
            Environment.SetEnvironmentVariable("DOTNET_ROOT_X64", system, EnvironmentVariableTarget.Process);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
            e is ArgumentException || e is NotSupportedException || e is System.Security.SecurityException) { }
    }
}
