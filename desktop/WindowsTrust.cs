using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Lacr;

internal static class WindowsTrust
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileData
    {
        internal uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] internal string Path;
        internal IntPtr Handle;
        internal IntPtr Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal IntPtr Policy, Client;
        internal uint UI, Revocation, Choice;
        internal IntPtr File;
        internal uint Action;
        internal IntPtr State, Url;
        internal uint ProviderFlags, UIContext;
        internal IntPtr SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertHeader { internal uint Size; internal IntPtr Context; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogInfo
    {
        internal uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogMember
    {
        internal uint Size, Version;
        [MarshalAs(UnmanagedType.LPWStr)] internal string CatalogPath, Tag, MemberPath;
        internal IntPtr FileHandle, Hash;
        internal uint HashSize;
        internal IntPtr CatalogContext, Admin;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem,
        string algorithm, IntPtr policy, uint flags);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, SafeFileHandle file,
        ref uint size, [Out] byte[] hash, uint flags);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash,
        uint size, uint flags, IntPtr previous);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr catalog, ref CatalogInfo info, uint flags);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, uint flags);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, int counter, uint counterIndex);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string drive, StringBuilder target, int length);

    internal static bool IsNativeDrive(string root)
    {
        if (new DriveInfo(root).DriveType != DriveType.Fixed) return false;
        var device = new StringBuilder(1024);
        return QueryDosDevice(root[..2], device, device.Capacity) != 0
            && device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool SamePath(FileStream stream)
    {
        var path = new StringBuilder(1024);
        uint count = GetFinalPathNameByHandle(stream.SafeFileHandle, path, (uint)path.Capacity, 0);
        return count > 0 && count < path.Capacity
            && path.ToString().Equals(@"\\?\" + stream.Name, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Publisher(FileStream stream) => SignedBy(stream, "miHoYo Co.,Ltd.");
    internal static bool OverseasPublisher(FileStream stream) => SignedBy(stream, "COGNOSPHERE PTE. LTD.");

    internal static string SystemPowerShellPath =>
        Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    internal static bool SystemPowerShell(FileStream stream) =>
        Environment.Is64BitProcess && Path.IsPathFullyQualified(SystemPowerShellPath) &&
        SystemPowerShellPath.Equals(stream.Name, StringComparison.OrdinalIgnoreCase) &&
        IsNativeDrive(Path.GetPathRoot(stream.Name)!) && SamePath(stream) &&
        (SignedBy(stream, "Microsoft Windows") || SystemCatalogMember(stream));

    // The inbox PowerShell executable can be a member of a signed Windows
    // catalog without carrying an embedded signature. Verify the actual member
    // via WTD_CHOICE_CATALOG, not just the certificate on the catalog file.
    private static bool SystemCatalogMember(FileStream stream)
    {
        if (!CryptCATAdminAcquireContext2(out var admin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0))
            return false;
        IntPtr catalog = IntPtr.Zero;
        try
        {
            var hash = new byte[32];
            uint size = (uint)hash.Length;
            stream.Position = 0;
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, stream.SafeFileHandle, ref size, hash, 0) ||
                size != hash.Length) return false;
            catalog = CryptCATAdminEnumCatalogFromHash(admin, hash, size, 0, IntPtr.Zero);
            if (catalog == IntPtr.Zero) return false;
            var info = new CatalogInfo { Size = (uint)Marshal.SizeOf<CatalogInfo>(), Path = "" };
            if (!CryptCATCatalogInfoFromContext(catalog, ref info, 0) ||
                !Path.IsPathFullyQualified(info.Path) || info.Path.StartsWith(@"\\", StringComparison.Ordinal))
                return false;
            var member = new CatalogMember
            {
                Size = (uint)Marshal.SizeOf<CatalogMember>(), CatalogPath = info.Path,
                Tag = Convert.ToHexString(hash), MemberPath = stream.Name,
                FileHandle = stream.SafeFileHandle.DangerousGetHandle(), Admin = admin
            };
            stream.Position = 0;
            return Verify(member, 2, "Microsoft Windows");
        }
        finally
        {
            if (catalog != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
            CryptCATAdminReleaseContext(admin, 0);
            GC.KeepAlive(stream);
        }
    }

    private static bool SignedBy(FileStream stream, string publisher)
    {
        var file = new FileData
        {
            Size = (uint)Marshal.SizeOf<FileData>(), Path = stream.Name,
            Handle = stream.SafeFileHandle.DangerousGetHandle()
        };
        try { return Verify(file, 1, publisher); }
        finally { GC.KeepAlive(stream); }
    }

    private static bool Verify<T>(T entry, uint choice, string publisher) where T : struct
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
        Marshal.StructureToPtr(entry, pointer, false);
        var trust = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(), UI = 2, Choice = choice, File = pointer,
            Action = 1, ProviderFlags = 0x1000 // WTD_CACHE_ONLY_URL_RETRIEVAL
        };
        try
        {
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref trust) != 0 || trust.State == IntPtr.Zero) return false;
            var provider = WTHelperProvDataFromStateData(trust.State);
            if (provider == IntPtr.Zero) return false;
            var signer = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
            if (signer == IntPtr.Zero) return false;
            var cert = WTHelperGetProvCertFromChain(signer, 0);
            if (cert == IntPtr.Zero) return false;
            var context = Marshal.PtrToStructure<ProviderCertHeader>(cert).Context;
            if (context == IntPtr.Zero) return false;
            using var verified = new X509Certificate2(context);
            return verified.GetNameInfo(X509NameType.SimpleName, false) == publisher;
        }
        finally
        {
            trust.Action = 2;
            WinVerifyTrust(new IntPtr(-1), ref action, ref trust);
            Marshal.DestroyStructure<T>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
    }
}
