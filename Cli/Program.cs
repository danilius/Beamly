using Beamly;

bool interactive = args.Length == 0;
try {
    if (interactive) {
        Console.Write("Camera IP address: ");
        string host = Console.ReadLine()?.Trim() ?? "";
        Console.Write("Archive folder (leave blank to list only): ");
        string folder = Console.ReadLine()?.Trim().Trim('"') ?? "";
        args = folder.Length == 0 ? [host] : [host, folder];
    }
    bool download = args[0] == "download";
    bool batch = args[0] == "batch";
    bool missing = args[0] == "missing";
    bool recheck = args[0] == "recheck";
    if ((download ? args.Length is < 4 or > 5 : batch ? args.Length < 4 :
         missing || recheck ? args.Length != 3 : args.Length > 2) || string.IsNullOrWhiteSpace(args[0])) {
        Console.WriteLine("Usage: Cli <camera-ip> [archive-folder]");
        Console.WriteLine("       Cli download <camera-ip> <filename> <output-file> [reference-file]");
        Console.WriteLine("       Cli batch <camera-ip> <output-folder> <filename> [filename ...]");
        Console.WriteLine("       Cli missing <camera-ip> <archive-folder>");
        Console.WriteLine("       Cli recheck <saved-report> <archive-folder>");
        return 2;
    }
    if (args.Length == 2 && !Directory.Exists(args[1])) throw new IOException("Archive folder unavailable.");
    var id = recheck ? Guid.Empty : Inventory.Identity(Inventory.Profile());
    if (batch || missing) {
        IEnumerable<Entry> SelectFiles(List<Entry> entries)
        {
            if (missing) {
                var results = Inventory.Compare(entries, Inventory.Local(args[2]));
                Console.WriteLine(Inventory.Summary(results));
                return results.Where(x => x.Status == "Missing").Select(x => x.File);
            }
            var lookup = entries.ToLookup(x => x.Name, StringComparer.OrdinalIgnoreCase);
            return args.Skip(3).Select(name => lookup[name].Count() == 1 ? lookup[name].Single()
                : throw new IOException($"Expected one camera file named {name}, found {lookup[name].Count()}."));
        }
        var log = new DownloadLog(Path.Combine(Inventory.Profile(), "downloads.tsv"));
        int saved = new Camera(args[1], id).Batch(args[2], SelectFiles, Console.Error.WriteLine,
            onSaved: (file, path, hash) => log.Add(path, file.Size!.Value, hash),
            beforeCopy: check => {
                if (check.Low) Console.Error.WriteLine($"Warning: camera battery is at {check.Level}%. Completed files are kept if it switches off.");
                return true;
            });
        Console.WriteLine($"Saved {saved} files.");
        return 0;
    }
    if (download) {
        string hash = new Camera(args[1], id).Download(args[2], args[3], args.ElementAtOrDefault(4), Console.Error.WriteLine);
        Console.WriteLine($"Saved {Path.GetFullPath(args[3])}\nSHA-256 {hash}");
        if (args.Length == 5) Console.WriteLine("Reference SHA-256 matches.");
        return 0;
    }
    var files = recheck ? Reports.ReadReport(args[1]) : new Camera(args[0], id).Scan(Console.Error.WriteLine);
    var rows = Inventory.Compare(files, args.Length > 1 ? Inventory.Local(args[^1]) : null);
    Console.WriteLine($"{"Status",-24} {"Filename",-16} {"Captured",-10} {"Camera bytes",12} {"Local bytes",12} Archive path");
    foreach (var row in rows) {
        var date = row.File.Captured.HasValue ? row.File.DateFolder : "-";
        Console.Write($"{row.Status,-24} {row.File.Name,-16} {date,-10} {row.File.Size?.ToString() ?? "?",12} ");
        if (row.Locations.Length == 0) Console.WriteLine();
        for (int i = 0; i < row.Locations.Length; i++) {
            var local = row.Locations[i];
            if (i > 0) Console.Write($"{"also",-66}");
            Console.WriteLine($"{local.Size?.ToString() ?? "?",12} {local.Path}");
        }
    }
    Console.WriteLine(Inventory.Summary(rows));
    return 0;
} catch (Exception e) {
    Console.Error.WriteLine($"Beamly failed. {e.Message}");
    return 1;
} finally {
    if (interactive) {
        Console.WriteLine("Press Enter to close.");
        Console.ReadLine();
    }
}

