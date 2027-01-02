using System.IO;
using Microsoft.Win32;

namespace Lacr;

// A one-shot game PlayerPrefs change, never a Windows display setting. CN and
// Bilibili both use YuanShen.exe and share a profile. Keep the original handle
// until launch is confirmed so rollback cannot follow a replaced registry key.
internal sealed class GenshinHdr : IDisposable
{
    internal interface IValue : IDisposable
    {
        object? Read();
        void Write(int? value);
    }

    private sealed class HdrValue(RegistryKey key) : IValue
    {
        private const string Name = "WINDOWS_HDR_ON_h3132281285";

        internal static IValue? Open(string path) =>
            Registry.CurrentUser.OpenSubKey(path, writable:true) is { } key ? new HdrValue(key) : null;

        public object? Read()
        {
            if (!key.GetValueNames().Contains(Name, StringComparer.OrdinalIgnoreCase)) return null;
            if (key.GetValueKind(Name) != RegistryValueKind.DWord) throw new InvalidDataException();
            return key.GetValue(Name) ?? throw new IOException();
        }

        public void Write(int? value)
        {
            if (value.HasValue) key.SetValue(Name, value.Value, RegistryValueKind.DWord);
            else key.DeleteValue(Name);
        }

        public void Dispose() => key.Dispose();
    }

    private IValue? pending;
    private readonly int? original;
    private readonly int written;

    private GenshinHdr(IValue value, int? original, int written)
    {
        pending=value;
        this.original=original;
        this.written=written;
    }

    internal static bool TryApply(string key, Install item, bool? enabled, out GenshinHdr? change) =>
        TryApply(key, item, enabled, HdrValue.Open, out change);

    // GameService has already verified and pinned this installation. Still
    // require both the channel and the executable to identify the same profile.
    internal static bool TryApply(string key, Install item, bool? enabled, Func<string,IValue?> open,
        out GenshinHdr? change)
    {
        change=null;
        if (enabled==null) return true;
        if (key!="hk4e" || !item.Ready || item.Path==null || !Path.IsPathFullyQualified(item.Path)) return false;
        string exe=Path.GetFileName(item.Path);
        string? path=item.Channel switch
        {
            "cn" or "bili" when exe.Equals("YuanShen.exe",StringComparison.OrdinalIgnoreCase) => @"Software\miHoYo\原神",
            "os" when exe.Equals("GenshinImpact.exe",StringComparison.OrdinalIgnoreCase) => @"Software\miHoYo\Genshin Impact",
            _ => null
        };
        if (path==null) return false;

        IValue? value=null;
        GenshinHdr? staged=null;
        try
        {
            value=open(path);
            if (value==null) return false;
            var before=value.Read();
            if (before is not (null or 0 or 1)) return false;
            int desired=enabled.Value ? 1 : 0;
            if (Equals(before,desired)) return true;
            if (!Equals(value.Read(),before)) return false;
            value.Write(desired);
            staged=new GenshinHdr(value,(int?)before,desired);
            if (!Equals(value.Read(),desired)) return false;
            change=staged;
            return true;
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return false; }
        finally
        {
            if (staged==null) value?.Dispose();
            else if (change==null) staged.Rollback();
        }
    }

    internal void Commit() => Interlocked.Exchange(ref pending,null)?.Dispose();

    internal bool Rollback()
    {
        using var value=Interlocked.Exchange(ref pending,null);
        if (value==null) return true;
        try
        {
            var current=value.Read();
            if (!Equals(current,written)) return Equals(current,original);
            value.Write(original);
            return Equals(value.Read(),original);
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return false; }
    }

    public void Dispose() => Rollback();
}
