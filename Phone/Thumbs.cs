namespace Beamly.Phone;

/// <summary>
/// Every camera thumbnail received so far, kept as JPEG bytes (small) and decoded only for the page on screen.
/// The background feed asks <see cref="Next"/> which file to fetch, so the page being viewed always comes first.
/// </summary>
static class Thumbs
{
    public const int PageSize = 12;
    static readonly object gate = new();
    static readonly Dictionary<Entry, byte[]?> images = [];
    static List<Entry>? order;
    static int page;

    /// <summary>Set once thumbnails are wanted (a scan ran or the Thumbs tab was opened).</summary>
    public static bool Wanted;
    public static string? Error;

    public static List<Entry>? Order { get { lock (gate) return order; } }
    public static int Page { get { lock (gate) return page; } set { lock (gate) page = Math.Max(0, value); } }
    public static int Pages { get { lock (gate) return order == null ? 0 : (order.Count + PageSize - 1) / PageSize; } }
    public static int Loaded { get { lock (gate) return images.Count; } }
    public static bool Complete { get { lock (gate) return order != null && images.Count >= order.Count; } }

    public static bool TryGet(Entry entry, out byte[]? jpeg) { lock (gate) return images.TryGetValue(entry, out jpeg); }

    public static Entry[] PageEntries()
    {
        lock (gate) return order == null ? [] : order.Skip(page * PageSize).Take(PageSize).ToArray();
    }

    public static void Reset(List<Entry>? files)
    {
        lock (gate) { images.Clear(); order = files; page = 0; Error = null; }
    }

    /// <summary>After a scan: keep what was received if the card is unchanged, otherwise start again.</summary>
    public static void Update(IReadOnlyList<Entry> inventory)
    {
        // Same order as Camera.Thumbnails: newest capture first.
        var files = inventory.Reverse().OrderByDescending(f => f.Captured).ToList();
        lock (gate) {
            if (order != null && order.Count == files.Count && order.ToHashSet().SetEquals(files)) { order = files; return; }
        }
        Reset(files);
    }

    internal static Entry? Next()
    {
        lock (gate) {
            if (order == null) return null;
            int start = Math.Min(page * PageSize, order.Count);
            for (int i = start; i < order.Count; i++) if (!images.ContainsKey(order[i])) return order[i];
            for (int i = 0; i < start; i++) if (!images.ContainsKey(order[i])) return order[i];
            return null;
        }
    }

    internal static void Add(Entry entry, byte[]? jpeg) { lock (gate) images[entry] = jpeg; }
}
