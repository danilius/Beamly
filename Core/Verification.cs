using System.Globalization;
using System.Security.Cryptography;

namespace Beamly;

/// <summary>
/// Remembers the SHA-256 of every file Beamly downloads, keyed by its archive path,
/// so the archive copy can be checked again before the card is formatted.
/// One line per file: hash, camera bytes, UTC time saved, location (a full Windows path or an Android document location).
/// </summary>
public sealed class DownloadLog(string path)
{
    public record Saved(long Size, string Hash);

    public void Add(string file, long size, string hash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Windows paths are normalised; other keys (Android document locations) are kept as given.
        var location = Path.IsPathFullyQualified(file) ? Path.GetFullPath(file) : file;
        if (location.Contains('\t') || location.Contains('\n')) throw new ArgumentException("Invalid archive location.");
        File.AppendAllText(path, $"{hash}\t{size}\t{DateTime.UtcNow:O}\t{location}{Environment.NewLine}");
    }

    public Dictionary<string, Saved> Read()
    {
        var saved = new Dictionary<string, Saved>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return saved;
        foreach (var line in File.ReadLines(path)) {
            var parts = line.Split('\t');
            if (parts.Length == 4 && parts[0].Length == 64 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                saved[parts[3]] = new(size, parts[0]); // A later download of the same path wins.
        }
        return saved;
    }
}

public record FormatReport(int Files, int HashVerified, int SizeOnly, Result[] NotSafe, Result[] Changed)
{
    /// <summary>Every camera file has an archive copy, and none failed its hash check.</summary>
    public bool Safe => Files > 0 && NotSafe.Length == 0;
}

public static class FormatCheck
{
    static bool Archived(Result row) => row.Status is "Match" or "Canon metadata appended";

    /// <summary>
    /// Decides whether the card can be formatted. A file is safe when its archive copy matches by name and size
    /// (or carries only an appended Canon trailer). Copies Beamly downloaded are also re-hashed: the first
    /// camera-size bytes must still equal the hash recorded at download time.
    /// </summary>
    /// <param name="key">The archive copy's download-log key. Default: its full Windows path.</param>
    /// <param name="open">Opens the archive copy for reading. Default: the file at its Windows path.</param>
    public static FormatReport Run(Result[] rows, IReadOnlyDictionary<string, DownloadLog.Saved> log,
        CancellationToken token = default, Action<int, int>? progress = null,
        Func<Entry, string?>? key = null, Func<Entry, Stream>? open = null)
    {
        key ??= e => e.LocalPath == null ? null : Path.GetFullPath(e.LocalPath);
        open ??= e => File.OpenRead(e.LocalPath!);
        int verified = 0, sizeOnly = 0;
        var notSafe = new List<Result>();
        var changed = new List<Result>();
        for (int i = 0; i < rows.Length; i++) {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(i + 1, rows.Length);
            var row = rows[i];
            var copy = row.Locations.FirstOrDefault();
            var id = copy == null ? null : key(copy);
            if (!Archived(row) || copy == null || row.File.Size is not long size) { notSafe.Add(row); continue; }
            if (id == null || !log.TryGetValue(id, out var saved) || saved.Size != size) { sizeOnly++; continue; }
            string actual;
            using (var stream = open(copy)) actual = PrefixHash(stream, size, token);
            if (actual == saved.Hash) verified++;
            else { notSafe.Add(row); changed.Add(row); }
        }
        return new(rows.Length, verified, sizeOnly, notSafe.ToArray(), changed.ToArray());
    }

    static string PrefixHash(Stream file, long length, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        for (long left = length; left > 0;) {
            token.ThrowIfCancellationRequested();
            int read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0) return "";
            hash.AppendData(buffer, 0, read);
            left -= read;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
