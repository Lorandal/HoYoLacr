using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Lacr;

// The host provides the two font bodies. Only this class chooses local paths,
// enforces byte limits and publishes a verified, read-locked pair.
internal sealed class ResourcePack : IDisposable
{
    private static readonly string[] Names = ["MiSansVF.ttf", "MiSansL3.otf"];
    private readonly List<FileStream> pins = [];
    internal string VfPath { get; }
    internal string L3Path { get; }

    private ResourcePack(string folder)
    {
        VfPath = Path.Combine(folder, Names[0]);
        L3Path = Path.Combine(folder, Names[1]);
    }

    public void Dispose()
    {
        foreach (var pin in pins) pin.Dispose();
    }

    internal static Task<ResourcePack?> Open(string root, CancellationToken ct) =>
        Task.Run<ResourcePack?>(async () =>
        {
            try
            {
                root = Local(root);
                CheckParents(root, false);
                using var gate = await Lock(root, false, ct);
                return Verify(Path.Combine(root, ResourceIdentity.Id), ct);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }, ct);

    internal static Task<ResourcePack?> OpenInstalled(CancellationToken ct) =>
        Task.Run<ResourcePack?>(() =>
        {
            try
            {
                var folder = Local(Path.Combine(AppContext.BaseDirectory, "Fonts"));
                CheckParents(folder, false);
                return Verify(folder, ct, installed:true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }, ct);

    internal static Task<ResourcePack> Deploy(string root, Func<string, Stream, CancellationToken, Task> fetch,
        CancellationToken ct) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(fetch);
        root = Local(root);
        CheckParents(root, true);
        using var gate = await Lock(root, true, ct);
        return await Install(root, fetch, ct);
    }, ct);

    // The empty coordination file lives beside the immutable content directory.
    // The OS releases its share locks on process exit. Opening is read-only and
    // does not need a lock file to be present on a pre-populated drive.
    private static async Task<FileStream?> Lock(string root, bool write, CancellationToken ct)
    {
        Require(ResourceIdentity.Id.Length == 64 && ResourceIdentity.Id.All(Uri.IsHexDigit) &&
            ResourceIdentity.Files.Length == Names.Length &&
            Names.All(name => ResourceIdentity.Files.Count(f => f.Name == name) == 1) &&
            ResourceIdentity.Files.All(f => f.Size > 0 && f.Sha256.Length == 64 && f.Sha256.All(Uri.IsHexDigit)));
        string path = Path.Combine(root, ResourceIdentity.Id + ".lock");
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var mode = FileMode.Open;
                try { Regular(path, false); }
                catch (FileNotFoundException)
                {
                    if (!write) return null;
                    mode = FileMode.CreateNew;
                }
                return new FileStream(path, mode, write ? FileAccess.ReadWrite : FileAccess.Read,
                    write ? FileShare.None : FileShare.Read);
            }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 or 80 or 183 &&
                                        Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(40, ct).ConfigureAwait(false);
            }
        }
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("字体文件不完整或与此版本不匹配。");
    }

    private static string Local(string path)
    {
        Require(Path.IsPathFullyQualified(path) &&
            char.IsAsciiLetter(path[0]) && path[1] == ':' && !path.AsSpan(2).Contains(':'));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static void Regular(string path, bool directory)
    {
        var attrs = File.GetAttributes(path);
        Require((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) ==
            (directory ? FileAttributes.Directory : 0));
    }

    private static void CheckParents(string folder, bool create)
    {
        var parents = new Stack<string>();
        for (var p = new DirectoryInfo(folder); p != null; p = p.Parent) parents.Push(p.FullName);
        foreach (string p in parents)
        {
            try { Regular(p, true); }
            catch (Exception e) when (create && e is FileNotFoundException or DirectoryNotFoundException)
            {
                Directory.CreateDirectory(p);
                Regular(p, true);
            }
        }
    }

    private static void CheckMembers(string folder, bool installed = false)
    {
        Regular(folder, true);
        foreach (string path in Directory.EnumerateFileSystemEntries(folder))
        {
            string name = Path.GetFileName(path);
            Require(Names.Contains(name) || (installed && name == "MiSans.LICENSE.txt"));
            Regular(path, false);
        }
    }

    private static FileStream Pin(string path)
    {
        Regular(path, false);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
    }

    private static ResourcePack Verify(string folder, CancellationToken ct, bool installed = false)
    {
        CheckMembers(folder, installed);
        var result = new ResourcePack(folder);
        try
        {
            byte[] buffer = new byte[65536];
            foreach (var file in ResourceIdentity.Files)
            {
                ct.ThrowIfCancellationRequested();
                var stream = Pin(Path.Combine(folder, file.Name));
                result.pins.Add(stream);
                Require(stream.Length == file.Size);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int n;
                while ((n = stream.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, n);
                }
                Require(Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase));
            }
            ct.ThrowIfCancellationRequested();
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static async Task<ResourcePack> Install(string root, Func<string, Stream, CancellationToken, Task> fetch,
        CancellationToken ct)
    {
        string target = Path.Combine(root, ResourceIdentity.Id);
        CheckParents(root, false);
        bool repair = Directory.Exists(target);
        if (repair)
        {
            CheckMembers(target);
            try { return Verify(target, ct); }
            catch (Exception e) when (e is InvalidDataException or FileNotFoundException) { }
        }

        // Stage on the same volume. No cancelled or unverified download can
        // displace the prior directory. Never recursively remove user files.
        string stage = target + ".new-" + Guid.NewGuid().ToString("N");
        string backup = target + ".old-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var file in ResourceIdentity.Files)
            {
                ct.ThrowIfCancellationRequested();
                CheckParents(stage, false);
                using var output = new FileStream(Path.Combine(stage, file.Name), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);
                using var bounded = new FontWriter(output, file.Size, ct);
                await fetch(file.Name, bounded, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                bounded.Finish();
                output.Flush(true);
            }
            CheckParents(stage, false);
            using (Verify(stage, ct)) { }
            if (repair) CheckMembers(target);
            ct.ThrowIfCancellationRequested();
            if (repair) Directory.Move(target, backup);
            try
            {
                Directory.Move(stage, target);
                try
                {
                    var ready = Verify(target, ct);
                    if (repair) Discard(backup);
                    return ready;
                }
                catch { Directory.Move(target, stage); throw; }
            }
            catch
            {
                if (repair && !Directory.Exists(target)) Directory.Move(backup, target);
                throw;
            }
        }
        finally { Discard(stage); }
    }

    private static void Discard(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            CheckParents(directory, false);
            CheckMembers(directory);
            foreach (string name in Names) File.Delete(Path.Combine(directory, name));
            Directory.Delete(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    // The callback never receives a file handle or a seekable stream. Serialize
    // writes and sealing, including retained references after a callback exits.
    // File I/O runs on the deployment worker, never the application's UI thread.
    private sealed class FontWriter(Stream output, long limit, CancellationToken lifetime) : Stream
    {
        private readonly Lock sync = new();
        private long remaining = limit;
        private bool closed;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite { get { lock (sync) return !closed; } }
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush()
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(closed, this);
                lifetime.ThrowIfCancellationRequested();
                output.Flush();
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(closed, this);
                lifetime.ThrowIfCancellationRequested();
                if (buffer.Length > remaining)
                {
                    // A caller swallowing the write error must not be able to commit.
                    remaining = -1;
                    throw new InvalidDataException("字体文件超出预期大小。");
                }
                output.Write(buffer);
                remaining -= buffer.Length;
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested) return ValueTask.FromCanceled(ct);
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        internal void Finish()
        {
            lock (sync)
            {
                closed = true;
                Require(remaining == 0);
            }
        }

        protected override void Dispose(bool disposing)
        {
            lock (sync) closed = true;
            base.Dispose(disposing);
        }
    }
}
