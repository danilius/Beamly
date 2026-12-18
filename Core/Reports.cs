namespace CardCheck;

public static class Reports
{
    public static List<Entry> ReadReport(string path, CancellationToken token = default)
    {
        var lines = File.ReadLines(path).Where(x => {
            token.ThrowIfCancellationRequested();
            return !string.IsNullOrWhiteSpace(x);
        }).ToArray();
        if (lines.Length < 2 || !lines[0].Contains("Camera bytes") || !lines[0].Contains("Captured"))
            throw new InvalidDataException("Expected a CardCheck report with capture dates and camera sizes.");
        var entries = new List<Entry>();
        foreach (var line in lines[1..^1]) {
            token.ThrowIfCancellationRequested();
            if (line.StartsWith("also ")) continue;
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^.+?\s{2,}(\S+)\s+(\d{2}_\d{2}_\d{4}|-)\s+(\d+|\?)(?:\s|$)");
            if (!m.Success) throw new InvalidDataException($"Invalid report row: {line}");
            var date = m.Groups[2].Value;
            var size = m.Groups[3].Value;
            entries.Add(new(m.Groups[1].Value, size == "?" ? null : long.Parse(size), "",
                date == "-" ? null : DateOnly.ParseExact(date, "dd_MM_yyyy", System.Globalization.CultureInfo.InvariantCulture)));
        }
        if (!lines[^1].StartsWith($"{entries.Count} files ")) throw new InvalidDataException("Incomplete report.");
        return entries;
    }
}
