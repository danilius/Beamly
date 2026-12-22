using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Security.Cryptography;

namespace Beamly;

/// <summary>The camera answered but would not open a session for this client: it is not registered for the connection in use.</summary>
public sealed class PairingRefusedException(uint code)
    : IOException($"Camera refused pairing ({code}). Check camera registration.");

public record Entry(string Name, long? Size, string Path, DateOnly? Captured = null)
{
    public string? LocalPath { get; init; }
    public string DateFolder => Captured?.ToString("dd_MM_yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "Undated";
}
public record Result(Entry File, string Status, Entry[] Locations)
{
    public bool NeedsReview => Status is not ("Missing" or "Match" or "Canon metadata appended" or "Listed");
    public string Location => Locations.FirstOrDefault()?.Path ?? "";
}

public static class Inventory
{
    public static IEnumerable<Entry> Local(string root)
    {
        var options = new EnumerationOptions {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
            yield return new(file.Name, file.Length, Path.GetRelativePath(root, file.FullName)) { LocalPath = file.FullName };
    }

    /// <param name="open">Opens an archive copy for the CR2 trailer check. Default: the file at its LocalPath.
    /// Android passes a content-resolver reader; a stream that cannot seek skips the check.</param>
    public static Result[] Compare(IEnumerable<Entry> card, IEnumerable<Entry>? archive, CancellationToken token = default,
        Func<Entry, Stream>? open = null)
    {
        token.ThrowIfCancellationRequested();
        var index = archive?.ToLookup(x => {
            token.ThrowIfCancellationRequested();
            return x.Name;
        }, StringComparer.OrdinalIgnoreCase);
        return card.Select(f => {
            token.ThrowIfCancellationRequested();
            if (index == null) return new Result(f, "Listed", []);
            var candidates = index[f.Name].ToArray();
            if (candidates.Length == 0) return new Result(f, "Missing", []);
            if (f.Captured.HasValue) {
                static string? Folder(Entry x) => Path.GetFileName(Path.GetDirectoryName(x.Path.Replace('\\', '/')));
                bool Dated(Entry x) => Folder(x) == f.DateFolder;
                candidates = candidates.Where(x => !DateOnly.TryParseExact(Folder(x), "dd_MM_yyyy",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None,
                    out var archivedDate) || archivedDate == f.Captured).ToArray();
                if (candidates.Length == 0) return new Result(f, "Missing", []);
                candidates = candidates.OrderByDescending(Dated).ToArray();
                if (!Dated(candidates[0])) return new Result(f, "Other folder", candidates);
                if (candidates.Count(Dated) > 1) return new Result(f, "Ambiguous", candidates);
            } else if (candidates.Length > 1) return new Result(f, "Ambiguous", candidates);

            var local = candidates[0];
            string status = (f.Size, local.Size) switch {
                (null, _) or (_, null) => "Unknown size",
                (long n, long size) when n == size => "Match",
                (long n, long size) when size < n => "Possibly incomplete",
                (long n, long size) when HasCanonTrailer(local, n, size, open) => "Canon metadata appended",
                _ => "Larger"
            };
            return new Result(f, status, candidates);
        }).ToArray();
    }

    static bool HasCanonTrailer(Entry local, long offset, long size, Func<Entry, Stream>? open)
    {
        // Observed EOS 80D layout: 28-byte header, declared payload, 64-byte footer.
        if (local.LocalPath == null || !local.Name.EndsWith(".cr2", StringComparison.OrdinalIgnoreCase)
            || offset < 2 || size - offset <= 92) return false;
        using var stream = open?.Invoke(local) ?? File.OpenRead(local.LocalPath);
        if (!stream.CanSeek) return false;
        if (stream.Length != size) throw new IOException($"File changed during comparison: {local.Path}");
        Span<byte> header = stackalloc byte[30];
        Span<byte> footer = stackalloc byte[64];
        stream.Position = offset - 2;
        stream.ReadExactly(header);
        stream.Position = size - 64;
        stream.ReadExactly(footer);
        ReadOnlySpan<byte> signature = "CANON OPTIONAL DATA\0"u8;
        long payload = size - offset - 92;
        return BinaryPrimitives.ReadUInt16BigEndian(header) == 0xffd9
            && header[2..].StartsWith(signature) && footer.StartsWith(signature)
            && BinaryPrimitives.ReadUInt32BigEndian(header[26..]) == payload
            && BinaryPrimitives.ReadUInt32BigEndian(footer[20..]) == payload
            && BinaryPrimitives.ReadUInt16BigEndian(footer[62..]) == 0xffd9;
    }

    // Settings folder. The first Beamly run copies the folder left by CardCheck, the app's former name,
    // so the saved camera, archive path and camera-approved client ID carry over.
    public static string Profile(string? root = null)
    {
        root ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var path = Path.Combine(root, "Beamly");
        var old = Path.Combine(root, "CardCheck");
        if (Directory.Exists(path) || !Directory.Exists(old)) return path;
        // Build the copy beside the target and move it into place, so a half-finished copy is never used.
        var temp = Directory.CreateDirectory(Path.Combine(root, $"Beamly.{Guid.NewGuid():N}.part")).FullName;
        try {
            foreach (var file in Directory.EnumerateFiles(old))
                File.Copy(file, Path.Combine(temp, Path.GetFileName(file)));
            Directory.Move(temp, path);
        } catch (IOException) when (Directory.Exists(path)) {
            // Another instance finished first.
        } finally {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
        return path;
    }

    public static Guid Identity(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "camera-client.txt");
        if (!File.Exists(path)) File.WriteAllText(path, Guid.NewGuid().ToString());
        return Guid.Parse(File.ReadAllText(path));
    }

    public static string Summary(Result[] rows) => $"{rows.Length} files  " +
        string.Join("  ", rows.GroupBy(r => r.Status).Select(g => $"{g.Key} {g.Count()}"));
}

/// <summary>Camera battery level (null if unknown) and the size of the copy about to start.</summary>
public record BatteryCheck(int? Level, int Files, long Bytes)
{
    public const int Threshold = 25;
    public bool Low => Level < Threshold;
}

public record TransferProgress(string Name, int Index, int Count, long Bytes, long Total);

public sealed partial class Camera(string host, Guid id, int port = 15740)
{
    uint transaction;
    static uint U(byte[] b, int offset = 0) => BitConverter.ToUInt32(b, offset);

    TcpClient Connect(CancellationToken token, bool retry = false)
    {
        var client = new TcpClient { NoDelay = true, ReceiveTimeout = 60000, SendTimeout = 10000 };
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            client.ConnectAsync(host, port, timeout.Token).AsTask().GetAwaiter().GetResult();
            return client;
        } catch (SocketException e) when (retry && e.SocketErrorCode == SocketError.ConnectionRefused) {
            // A new preview page can arrive while the camera is closing the last session.
            client.Dispose();
            Task.Delay(1200, token).GetAwaiter().GetResult();
            return Connect(token);
        } catch { client.Dispose(); throw; }
    }

    static void Send(Stream stream, uint kind, Action<BinaryWriter>? write = null)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        w.Write(0);
        w.Write(kind);
        write?.Invoke(w);
        buffer.Position = 0;
        w.Write((int)buffer.Length);
        buffer.WriteTo(stream);
    }

    static (uint kind, uint length) Header(Stream stream)
    {
        var header = new byte[8];
        while (true) {
            stream.ReadExactly(header);
            var length = U(header);
            if (length < 8) throw new InvalidDataException("Invalid PTP/IP frame.");
            var kind = U(header, 4);
            if (kind == 13 && length == 8) { Send(stream, 14); continue; }
            return (kind, length - 8);
        }
    }

    static (uint kind, byte[] data) Receive(Stream stream)
    {
        var (kind, length) = Header(stream);
        if (length > 16777216) throw new InvalidDataException("Oversized control packet.");
        var body = new byte[length];
        stream.ReadExactly(body);
        if (kind == 5) throw new PairingRefusedException(U(body));
        return (kind, body);
    }

    sealed class ResponseError(ushort operation, ushort response)
        : IOException($"PTP operation 0x{operation:X4} returned 0x{response:X4}.")
    {
        public ushort Code => response;
    }

    byte[] Request(Stream s, ushort code, params uint[] args) => Exchange(s, code, null, args);

    // Operation with an outgoing data phase, such as setting a property value.
    byte[] RequestOut(Stream s, ushort code, byte[] output, params uint[] args) => Exchange(s, code, output, args);

    byte[] Exchange(Stream s, ushort code, byte[]? output, uint[] args)
    {
        uint tx = transaction++;
        Send(s, 6, w => {
            w.Write(output == null ? 1u : 2u); // Data phase: none or outgoing
            w.Write(code);
            w.Write(tx);
            foreach (var arg in args) w.Write(arg);
        });
        if (output != null) {
            Send(s, 9, w => { w.Write(tx); w.Write((ulong)output.Length); });
            Send(s, 12, w => { w.Write(tx); w.Write(output); });
        }
        using var data = new MemoryStream();
        ulong? expected = null;
        while (true) {
            var (kind, b) = Receive(s);
            if (kind == 8) continue;
            if (U(b, kind == 7 ? 2 : 0) != tx) throw new InvalidDataException("Unexpected transaction ID.");
            switch (kind) {
                case 9:
                    expected = BitConverter.ToUInt64(b, 4);
                    break;
                case 10:
                case 12:
                    if (data.Length + b.Length > 33554436) throw new InvalidDataException("Metadata exceeds 32 MiB.");
                    data.Write(b, 4, b.Length - 4);
                    break;
                case 7:
                    var rc = BitConverter.ToUInt16(b);
                    if (rc != 0x2001) throw new ResponseError(code,rc);
                    if (expected != null && expected != ulong.MaxValue && expected != (ulong)data.Length)
                        throw new InvalidDataException("Incomplete camera response.");
                    return data.ToArray();
                default: throw new InvalidDataException($"Unexpected packet {kind}.");
            }
        }
    }

    static IEnumerable<uint> Values(byte[] b)
    {
        if (b.Length < 4 || U(b) * 4L + 4 != b.Length) throw new InvalidDataException("Invalid camera list.");
        for (int i = 4; i < b.Length; i += 4) yield return U(b, i);
    }

    public List<Entry> Scan(Action<string>? progress = null, CancellationToken token = default) => Session(progress, null, token);

    static string Hash(string path, CancellationToken token = default)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashDataAsync(file, token).AsTask().GetAwaiter().GetResult());
    }

    public string Download(string name, string destination, string? reference = null, Action<string>? progress = null)
    {
        var full = Path.GetFullPath(destination);
        var archive = new FolderArchive(Path.GetDirectoryName(full)!);
        var file = Path.GetFileName(full);
        if (archive.Exists("", file)) throw new IOException($"Destination already exists: {destination}");
        var expected = reference == null ? null : Hash(reference);
        string? hash = null;
        Session(progress, (s, files) => {
            var matches = files.Where(f => f.file.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) throw new IOException($"Expected one camera file named {name}, found {matches.Length}.");
            hash = Save(s, matches[0], archive, "", file, expected, progress).hash;
        });
        return hash!;
    }

    public int Batch(string root, Func<List<Entry>, IEnumerable<Entry>> select, Action<string>? progress = null,
        Action<TransferProgress>? transfer = null, CancellationToken token = default, Action<Entry,string,string>? onSaved = null,
        Func<BatteryCheck,bool>? beforeCopy = null) =>
        Batch(new FolderArchive(root), select, progress, transfer, token, onSaved, beforeCopy);

    /// <summary>Copies the selected files into dated folders of the archive in one session.
    /// onSaved receives the file, its archive location and its SHA-256.</summary>
    public int Batch(IArchive archive, Func<List<Entry>, IEnumerable<Entry>> select, Action<string>? progress = null,
        Action<TransferProgress>? transfer = null, CancellationToken token = default, Action<Entry,string,string>? onSaved = null,
        Func<BatteryCheck,bool>? beforeCopy = null)
    {
        int saved = 0;
        Session(progress, (s, files) => {
            var selected = select(files.Select(x => x.file).ToList()).Select(x => x.Path).ToHashSet();
            var jobs = files.Where(x => selected.Contains(x.file.Path)).ToList();
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string Target(Entry file) => archive.Describe(file.DateFolder, file.Name);
            foreach (var (file, _) in jobs) {
                token.ThrowIfCancellationRequested();
                if (file.Name is "." or ".." || file.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || file.Name.IndexOfAny(['/', '\\', ':']) >= 0
                    || file.Name.TrimEnd(' ', '.') != file.Name || string.IsNullOrWhiteSpace(file.Name))
                    throw new IOException("Invalid camera filename.");
                if (!targets.Add(Target(file))) throw new IOException($"Duplicate destination: {Target(file)}");
                if (archive.Exists(file.DateFolder, file.Name)) throw new IOException($"Destination already exists: {Target(file)}");
                if (file.Size is not > 0) throw new IOException($"Unknown or empty size: {file.Name}");
            }
            long total = jobs.Sum(j => j.file.Size!.Value);
            // Last chance to stop before a long transfer drains a low battery.
            if (jobs.Count > 0 && beforeCopy != null && !beforeCopy(new(Battery(s), jobs.Count, total))) return;
            long completed = 0;
            foreach (var job in jobs) {
                token.ThrowIfCancellationRequested();
                progress?.Invoke($"[{saved + 1}/{jobs.Count}] {Target(job.file)}");
                void Report(long current) => transfer?.Invoke(new(job.file.Name, saved + 1, jobs.Count, completed + current, total));
                Report(0);
                var (hash, location) = Save(s, job, archive, job.file.DateFolder, job.file.Name, null, progress, Report, token);
                completed += job.file.Size!.Value;
                saved++;
                onSaved?.Invoke(job.file, location, hash);
                progress?.Invoke($"Saved {location} SHA-256 {hash}");
            }
        }, token);
        return saved;
    }

    (string hash, string location) Save(Stream s, (Entry file, uint handle) job, IArchive archive, string folder, string name,
        string? expected, Action<string>? progress, Action<long>? transfer = null, CancellationToken token = default)
    {
        if (job.file.Size is not > 0) throw new IOException("Camera file size unavailable or empty.");
        using var pending = archive.Create(folder, name);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        GetObject(s, job.handle, pending.Output, hash, job.file.Size.Value, progress, transfer, token);
        token.ThrowIfCancellationRequested();
        var actual = Convert.ToHexString(hash.GetHashAndReset());
        if (expected != null && actual != expected)
            throw new InvalidDataException($"SHA-256 mismatch. Received {actual}, expected {expected}.");
        token.ThrowIfCancellationRequested();
        return (actual, pending.Commit());
    }

    void GetObject(Stream s, uint handle, Stream output, System.Security.Cryptography.IncrementalHash hash, long size, Action<string>? progress, Action<long>? transfer, CancellationToken token)
    {
        uint tx = transaction++;
        Send(s, 6, w => { w.Write(1u); w.Write((ushort)0x1009); w.Write(tx); w.Write(handle); });
        var buffer = new byte[65536];
        bool started = false, ended = false;
        long written = 0, next = 0;
        while (true) {
            var (kind, length) = Header(s);
            if (kind == 7) {
                if (length is < 6 or > 26) throw new InvalidDataException("Invalid response.");
                s.ReadExactly(buffer, 0, (int)length);
                var code = BitConverter.ToUInt16(buffer);
                if (U(buffer, 2) != tx || code != 0x2001) throw new IOException($"GetObject failed (0x{code:X4}).");
                if (!ended || written != size) throw new InvalidDataException($"Incomplete download ({written}/{size} bytes).");
                return;
            }
            if (length < 4 || ended) throw new InvalidDataException("Invalid download frame.");
            s.ReadExactly(buffer, 0, 4);
            if (U(buffer) != tx) throw new InvalidDataException("Unexpected transaction ID.");
            if (kind == 9 && !started && length == 12) {
                s.ReadExactly(buffer, 0, 8);
                ulong declared = BitConverter.ToUInt64(buffer);
                if (declared != ulong.MaxValue && declared != (ulong)size)
                    throw new InvalidDataException($"Camera advertised {size} bytes but offered {declared}.");
                started = true;
                continue;
            }
            if (!started || kind is not (10 or 12) || length - 4 > size - written)
                throw new InvalidDataException("Unexpected download data.");
            ended = kind == 12;
            for (long remaining = length - 4; remaining > 0;) {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(remaining, buffer.Length);
                s.ReadExactly(buffer, 0, count);
                output.Write(buffer, 0, count);
                hash.AppendData(buffer, 0, count);
                remaining -= count;
                written += count;
                if (written >= next || written == size) {
                    progress?.Invoke($"Downloaded {written:N0} / {size:N0} bytes");
                    transfer?.Invoke(written);
                    next = written + (transfer == null ? 2097152 : 524288);
                }
            }
        }
    }

    Entry? ReadEntry(Stream s, uint store, uint handle)
    {
        var info = Request(s, 0x1008, handle);
        if (info.Length < 53) throw new InvalidDataException("Short ObjectInfo.");
        if (BitConverter.ToUInt16(info, 4) == 0x3001) return null;
        int count = info[52];
        if (count < 2 || info.Length < 53 + 2 * count) throw new InvalidDataException("Invalid filename.");
        var name = Encoding.Unicode.GetString(info, 53, (count - 1) * 2);
        uint size = U(info, 8);
        // PTP CaptureDate immediately follows the counted UTF-16 filename.
        int offset = 53 + 2 * count;
        DateOnly? captured = null;
        if (info.Length >= offset + 17 && info[offset] >= 9 &&
            DateOnly.TryParseExact(Encoding.Unicode.GetString(info, offset + 1, 16),
                "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
            captured = date;
        return new(name, size == uint.MaxValue ? null : size, $"{store:X8}/{handle:X8}", captured);
    }

    // On subsequent pages revalidate the requested objects instead of rescanning the card.
    public List<Entry> Thumbnails(IReadOnlyList<Entry>? inventory, int page, int pageSize,
        Action<Entry, byte[]?> receive, CancellationToken token = default, Action<string>? progress = null, string? fileName = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize,1);
        List<Entry> ordered = [];
        Session(progress, (s, files) => {
            ordered = inventory?.ToList() ?? files.Select(x => x.file).Reverse()
                .OrderByDescending(f => f.Captured).ToList();
            if (fileName != null) ordered = [ordered.Single(f => f.Name == fileName)];
            foreach (var entry in ordered.Skip(checked(page*pageSize)).Take(pageSize)) {
                token.ThrowIfCancellationRequested();
                receive(entry,Thumbnail(s,entry,inventory != null));
            }
        }, token, inventory != null);
        return ordered;
    }

    /// <summary>
    /// Streams thumbnails in one session. Before each file it asks <paramref name="next"/> which file to fetch,
    /// so the caller can move the page being viewed to the front; null ends the session.
    /// </summary>
    public void ThumbnailFeed(IReadOnlyList<Entry>? inventory, Action<List<Entry>> ordered, Func<Entry?> next,
        Action<Entry, byte[]?> receive, CancellationToken token = default, Action<string>? progress = null,
        Action<CameraInfo>? body = null)
    {
        Session(progress, (s, files) => {
            if (body != null) body(ReadBody(s,token));
            if (inventory == null) ReadInventory(s,files,progress,token);
            ordered(inventory?.ToList() ?? files.Select(x => x.file).Reverse().OrderByDescending(f => f.Captured).ToList());
            while (next() is { } entry) {
                token.ThrowIfCancellationRequested();
                receive(entry,Thumbnail(s,entry,inventory != null));
            }
        }, token, skipScan:true);
    }

    byte[]? Thumbnail(Stream s, Entry entry, bool check)
    {
        var parts = entry.Path.Split('/');
        uint handle = Convert.ToUInt32(parts[1],16);
        if (check && ReadEntry(s,Convert.ToUInt32(parts[0],16),handle) != entry)
            throw new IOException("Card contents changed. Refresh thumbnails.");
        try { return Request(s,0x100A,handle); }
        catch (ResponseError e) when (e.Code is 0x200A or 0x2005 or 0x2014) {
            return null; // No thumbnail, unsupported operation, or unsupported format.
        }
    }

    List<Entry> Session(Action<string>? progress, Action<Stream, List<(Entry file, uint handle)>>? transfer,
        CancellationToken token = default, bool skipScan = false)
    {
        token.ThrowIfCancellationRequested();
        transaction = 0;
        progress?.Invoke("Connecting. Approve Beamly on the camera if prompted.");
        // Closing both sockets interrupts pending synchronous reads, including pairing.
        using var client = Connect(token, retry:true);
        using var stopCommand = token.Register(client.Dispose);
        var s = client.GetStream();
        Send(s, 1, w => {
            w.Write(id.ToByteArray());
            w.Write(Encoding.Unicode.GetBytes("Beamly\0"));
            w.Write(0x10000);
        });
        var (kind, ack) = Receive(s);
        if (kind != 2) throw new IOException("Expected command channel acknowledgement.");
        using var events = Connect(token);
        using var stopEvents = token.Register(events.Dispose);
        var es = events.GetStream();
        Send(es, 3, w => w.Write(U(ack)));
        if (Receive(es).kind != 4) throw new IOException("Event channel failed.");
        _ = Task.Run(() => {
            try { while (Receive(es).kind == 8) { } }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        });
        Request(s, 0x1002, 1);
        var files = new List<(Entry file, uint handle)>();
        if (!skipScan) ReadInventory(s, files, progress, token);
        token.ThrowIfCancellationRequested();
        transfer?.Invoke(s, files);
        Request(s, 0x1003);
        return files.Select(x => x.file).ToList();
    }

    void ReadInventory(Stream s, List<(Entry file, uint handle)> files, Action<string>? progress, CancellationToken token)
    {
        var stores = Values(Request(s, 0x1004)).ToArray();
        if (stores.Length == 0) throw new IOException("No accessible memory card.");
        foreach (uint store in stores) {
            int i = 0;
            var handles = Values(Request(s, 0x1007, store, 0, 0)).ToArray();
            foreach (uint handle in handles) {
                token.ThrowIfCancellationRequested();
                if (i++ % 25 == 0) progress?.Invoke($"Reading object {i} of {handles.Length}");
                if (ReadEntry(s, store, handle) is { } entry) files.Add((entry,handle));
            }
        }
    }
}


