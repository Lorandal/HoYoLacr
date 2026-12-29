using System.IO;
using System.Security.Cryptography;

namespace Lacr;

internal static class ComponentFile
{
    internal static byte[] Resource(string name)
    {
        using var stream = typeof(ComponentFile).Assembly.GetManifestResourceStream("tools." + name)
            ?? throw new InvalidDataException();
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static void Write(string path, byte[] bytes, bool replace)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string DirectoryFor(string root, string component)
    {
        if (!Path.IsPathFullyQualified(root) || !RegisteredInstallations.OrdinaryFolder(root))
            throw new InvalidDataException();
        string dir = root;
        foreach (string name in new[] { "启动组件", component })
        {
            dir = Path.Combine(dir, name);
            Directory.CreateDirectory(dir);
            if (!RegisteredInstallations.OrdinaryFolder(dir)) throw new InvalidDataException();
        }
        return dir;
    }

    internal static FileStream OpenVerified(string path, string digest, Func<byte[]> load)
    {
        if (!File.Exists(path))
        {
            var bytes = load();
            if (Convert.ToHexString(SHA256.HashData(bytes)) != digest) throw new InvalidDataException();
            Write(path, bytes, false);
        }
        var file = RegisteredInstallations.OpenFile(path, 8 * 1024 * 1024);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(file)) != digest) throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
