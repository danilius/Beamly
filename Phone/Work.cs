using Android.Content;
using Android.Net;
using Beamly;
using Color = Android.Graphics.Color;

namespace Beamly.Phone;

/// <summary>Saved settings: camera address and identity, and where downloads go.</summary>
static class Store
{
    static ISharedPreferences Prefs(Context c) => c.GetSharedPreferences("beamly", FileCreationMode.Private)!;
    public static string Host(Context c) => Prefs(c).GetString("host", "") ?? "";
    public static Guid? CameraId(Context c) => Guid.TryParse(Prefs(c).GetString("camera", ""), out var id) ? id : null;
    public static string? Tree(Context c) => Prefs(c).GetString("tree", null);
    public static bool Gallery(Context c) => Prefs(c).GetString("destination", "gallery") == "gallery";

    public static void SaveCamera(Context c, string host, Guid? id) =>
        Prefs(c).Edit()!.PutString("host", host)!.PutString("camera", id?.ToString() ?? "")!.Apply();

    /// <summary>Minutes between connection checks; 0 checks only when the app opens.</summary>
    public static int CheckMinutes(Context c) => Prefs(c).GetInt("checkMinutes", 2);
    public static void SaveCheckMinutes(Context c, int minutes) => Prefs(c).Edit()!.PutInt("checkMinutes", minutes)!.Apply();

    public static string CameraSsid(Context c) => Prefs(c).GetString("ssid", "") ?? "";
    // The camera's own Wi-Fi password, as shown on its screen; kept in this app's private settings.
    public static string CameraPassword(Context c) => Prefs(c).GetString("ssidPassword", "") ?? "";
    public static void SaveCameraWifi(Context c, string ssid, string password) =>
        Prefs(c).Edit()!.PutString("ssid", ssid)!.PutString("ssidPassword", password)!.Apply();

    public static void SaveDestination(Context c, bool gallery, string? tree = null)
    {
        var edit = Prefs(c).Edit()!.PutString("destination", gallery ? "gallery" : "tree")!;
        if (tree != null) edit.PutString("tree", tree);
        edit.Apply();
    }

    public static Guid Identity(Context c) => Inventory.Identity(c.FilesDir!.AbsolutePath);
    public static DownloadLog Log(Context c) => new(Path.Combine(c.FilesDir!.AbsolutePath, "downloads.tsv"));

    /// <summary>The chosen destination, or null when "Choose folder" was picked but no folder is saved.</summary>
    public static IPhoneArchive? Archive(Context c) =>
        Gallery(c) ? new GalleryArchive(c) : Tree(c) is { } tree ? new TreeArchive(c, Android.Net.Uri.Parse(tree)!) : null;
}

/// <summary>
/// Routes this app's sockets over Wi-Fi, even when the camera's network has no internet. With no Wi-Fi
/// network (the camera joined this phone's hotspot) nothing is bound: the hotspot's addresses are local.
/// </summary>
sealed class WifiRoute : IDisposable
{
    readonly ConnectivityManager manager;
    readonly bool bound;
    public WifiRoute(Context c)
    {
        manager = (ConnectivityManager)c.GetSystemService(Context.ConnectivityService)!;
#pragma warning disable CA1422
        // The camera's own Wi-Fi comes first when Beamly holds it; the phone may also be on home Wi-Fi.
        var wifi = CameraWifi.Network ?? manager.GetAllNetworks().FirstOrDefault(n =>
            manager.GetNetworkCapabilities(n)?.HasTransport(TransportType.Wifi) == true);
#pragma warning restore CA1422
        bound = wifi != null && manager.BindProcessToNetwork(wifi);
    }
    public void Dispose() { if (bound) manager.BindProcessToNetwork(null); }
}

record Saved(DateTime At, Entry File, string Location);

/// <summary>
/// Everything the app is doing, kept outside the screens so a download carries on when the screen locks
/// or another screen is open. Screens subscribe to Changed and redraw from these fields.
/// </summary>
static class Work
{
    public static event Action? Changed;
    public static string Headline = "Ready to scan",
        Status = "Download missing files, or press Scan Camera to see how many need copying.",
        Summary = "", Amount = "", CameraName = "EOS camera";

    public enum Reach { Unknown, Checking, Online, Offline }
    /// <summary>Whether the camera answered last time: drives the dot beside its name.</summary>
    public static Reach Connection = Reach.Unknown;
    public static Color Lamp => Connection switch {
        Reach.Online => Look.Good, Reach.Offline => Look.Fault, Reach.Checking => Look.AmberText, _ => Look.Idle
    };
    public static double Progress;
    public static bool Copying, Busy;
    public static Result[] Rows = [];
    public static string? RowsArchive;
    public static Result[] NotSafe = [];
    public static readonly List<Saved> History = [];
    public static CameraInfo? Body;
    public static string? BodyMessage;
    public static BatteryCheck? Question;
    static TaskCompletionSource<bool>? answer;
    static CancellationTokenSource? cts;

    public static bool Running => cts != null;
    static void Notify() => Changed?.Invoke();

    public static void Cancel()
    {
        if (cts == null || cts.IsCancellationRequested) return;
        Headline = "Cancelling…";
        Status = "Finishing cleanup…";
        cts.Cancel();
        answer?.TrySetResult(false);
        Notify();
    }

    /// <summary>The user's reply to the low-battery question.</summary>
    public static void Answer(bool copy)
    {
        Question = null;
        answer?.TrySetResult(copy);
        Notify();
    }

    static string Size(double bytes) => bytes >= 1e9 ? $"{bytes / 1e9:0.##} GB" : $"{bytes / 1e6:0.##} MB";
    static void Mark(Reach state) => Connection = state;

    /// <summary>Failures that mean the camera cannot be used right now, as opposed to a problem with a file or the archive.</summary>
    static bool Unreachable(Exception e) =>
        e is PairingRefusedException or System.Net.Sockets.SocketException or TimeoutException
        || e.InnerException is System.Net.Sockets.SocketException;

    // Runs one camera operation on a worker thread with Wi-Fi routing and cancellation.
    static async Task Run(Context c, string connecting, Action<CancellationToken> body, Action<Exception, bool> failed)
    {
        if (Running) return;
        cts = new CancellationTokenSource();
        var token = cts.Token;
        var before = Connection;
        Busy = true;
        Progress = 0;
        Headline = connecting;
        Status = "Connecting to the camera…";
        Summary = Amount = "";
        if (Connection != Reach.Online) Mark(Reach.Checking);
        Notify();
        await StopFeed();
        try {
            await Task.Run(() => {
                CameraWifi.EnsureJoined(TimeSpan.FromSeconds(15));
                using var route = new WifiRoute(c);
                body(token);
            });
        } catch (Exception e) {
            var cause = e is AggregateException a ? a.GetBaseException() : e;
            if (!token.IsCancellationRequested && Unreachable(cause)) Mark(Reach.Offline);
            failed(cause, token.IsCancellationRequested);
        } finally {
            cts.Dispose();
            cts = null;
            Busy = Copying = false;
            Question = null;
            if (Connection == Reach.Checking) Connection = before;
            Notify();
            StartFeed(c);
        }
    }

    static Camera Open(Context c)
    {
        var host = Store.Host(c);
        if (!System.Net.IPAddress.TryParse(host, out _)) throw new IOException("Set the camera address in Settings.");
        return new Camera(host, Store.Identity(c));
    }

    static void Failed(Exception e, bool cancelled, bool copy, int saved, int total)
    {
        if (cancelled) {
            Headline = "Cancelled";
            Status = total > 0 ? $"{saved} of {total} files saved. Completed files kept." : "Scan cancelled. No files copied.";
            Summary = "Download skips files already saved.";
        } else {
            Headline = copy ? "Download stopped" : "Scan stopped";
            Status = e.Message;
            Summary = "Check the archive and wake the camera before retrying.";
            Mark(Reach.Offline);
        }
    }

    public static void ShowRows(Result[] results, string archive)
    {
        Rows = results.OrderByDescending(r => r.NeedsReview).ThenByDescending(r => r.Status == "Missing").ToArray();
        RowsArchive = archive;
        NotSafe = [];
        var missing = Rows.Where(r => r.Status == "Missing").ToArray();
        int review = Rows.Count(r => r.NeedsReview);
        Headline = missing.Length switch { 0 => "No missing files", 1 => "1 file to copy", _ => $"{missing.Length:N0} files to copy" };
        Amount = missing.Any(m => m.File.Size == null) ? "Size unknown" : Size(missing.Sum(m => m.File.Size ?? 0));
        Summary = $"{Rows.Length:N0} on camera / {Rows.Count(r => r.Status == "Match"):N0} matched";
        Status = review switch {
            0 => "No conflicts found.",
            1 => Explain(Rows[0]),
            _ => $"{review:N0} files need review. Open Files to see them."
        };
    }

    public static string Explain(Result row)
    {
        string reason = row.Status switch {
            "Possibly incomplete" => $"archive copy is {row.File.Size - row.Locations[0].Size:N0} bytes smaller than the camera file",
            "Larger" => "archive copy is larger and has no recognised Canon trailer",
            "Other folder" => $"same name found outside {row.File.DateFolder}",
            "Ambiguous" => "multiple archive copies could match",
            "Unknown size" => "file size unavailable",
            _ => row.Status
        };
        return $"{row.File.Name} - {reason}.";
    }

    /// <summary>Info (copy false) scans and compares; Download (copy true) also copies missing or selected files.</summary>
    public static Task Scan(Context c, bool copy, Entry[]? selected = null)
    {
        int saved = 0, total = 0;
        var archive = Store.Archive(c);
        if (archive == null) {
            Headline = "Choose an archive";
            Status = "Tap Change to pick a folder or use the phone gallery.";
            Notify();
            return Task.CompletedTask;
        }
        if (copy) TransferService.Start(c);
        var started = DateTime.UtcNow;
        return Run(c, "Connecting…", token => {
            var camera = Open(c);
            void Report(string message)
            {
                if (!message.StartsWith("Reading object") && !message.StartsWith("Checking archive")) return;
                Headline = message.StartsWith("Reading") ? "Scanning camera…" : "Checking archive…";
                Status = message;
                Mark(Reach.Online);
                Notify();
            }
            Result[] Compare(List<Entry> files) =>
                Inventory.Compare(files, archive.List(token), token, e => Content.Open(c, e));
            List<Entry> inventory = [];
            Result[]? comparison = null;
            if (!copy) inventory = camera.Scan(Report, token);
            else {
                var log = Store.Log(c);
                camera.Batch(archive, files => {
                    inventory = files;
                    Report("Checking archive for missing files…");
                    comparison = Compare(files);
                    ShowRows(comparison, archive.Label);
                    Notify();
                    if (selected == null) return comparison.Where(r => r.Status == "Missing").Select(r => r.File);
                    static (string, DateOnly?, long?) Key(Entry f) => (f.Name, f.Captured, f.Size);
                    var keys = selected.Select(Key).ToHashSet();
                    var picked = files.Where(f => keys.Contains(Key(f))).ToList();
                    if (keys.Count != selected.Length || picked.Count != keys.Count)
                        throw new IOException("Camera files changed. Scan again.");
                    return picked;
                }, Report, t => {
                    total = t.Count;
                    Copying = true;
                    var rate = t.Bytes / Math.Max((DateTime.UtcNow - started).TotalSeconds, .01);
                    Progress = 100.0 * t.Bytes / t.Total;
                    Amount = $"{Progress:0}%";
                    Headline = $"Copying {t.Index:N0} of {t.Count:N0}";
                    Status = $"{t.Name} • {Size(t.Bytes)} of {Size(t.Total)}";
                    if (rate > 0) {
                        var eta = TimeSpan.FromSeconds(Math.Min(86399, Math.Ceiling((t.Total - t.Bytes) / rate)));
                        Summary = $"{Size(rate)}/s / {t.Count - t.Index:N0} queued / {eta:hh\\:mm\\:ss} left";
                    }
                    Notify();
                }, token, (file, location, hash) => {
                    log.Add(location, file.Size!.Value, hash);
                    saved++;
                    lock (History) History.Insert(0, new(DateTime.Now, file, location));
                    Notify();
                }, check => {
                    if (!check.Low) return true;
                    answer = new TaskCompletionSource<bool>();
                    Question = check;
                    Notify();
                    // No reply within two minutes counts as No; the card is left as it was.
                    var reply = answer.Task.Wait(TimeSpan.FromMinutes(2)) && answer.Task.Result;
                    Question = null;
                    if (!reply) {
                        Headline = "Download not started";
                        Status = $"Camera battery is at {check.Level}%. Charge it, or press Download and choose Copy anyway.";
                        Notify();
                    }
                    return reply;
                });
            }
            Thumbs.Update(inventory);
            Thumbs.Wanted = true;
            var results = saved == 0 && comparison != null ? comparison : Compare(inventory);
            token.ThrowIfCancellationRequested();
            bool declined = Headline == "Download not started";
            var (h, s) = (Headline, Status);
            ShowRows(results, archive.Label);
            if (declined) (Headline, Status) = (h, s);
            if (saved > 0) {
                Headline = $"{saved:N0} {(saved == 1 ? "file" : "files")} saved";
                Amount = "";
                Progress = 100;
            }
            Mark(Reach.Online);
        }, (e, cancelled) => Failed(e, cancelled, copy, saved, total));
    }

    public static Task ReadBody(Context c) => Run(c, "Reading camera…", token => {
        var info = Open(c).ReadCameraInfo(token);
        Body = info;
        BodyMessage = null;
        var model = info.Model.StartsWith("Canon ", StringComparison.OrdinalIgnoreCase) ? info.Model[6..] : info.Model;
        if (model.Length > 0) CameraName = model;
        Headline = "Camera read";
        Status = "Camera information updated.";
        Mark(Reach.Online);
    }, (e, cancelled) => {
        BodyMessage = cancelled ? "Camera check cancelled." : e.Message;
        Headline = "Ready to scan";
    });

    public static Task SetClock(Context c) => Run(c, "Setting clock…", token => {
        Open(c).SetClock(token);
        Headline = "Clock set";
        Status = "Camera clock set from this phone.";
    }, (e, cancelled) => { BodyMessage = cancelled ? "Clock change cancelled." : e.Message; });

    static CancellationTokenSource? feedCts;
    static Task? feedTask;
    static volatile bool feedStop;

    /// <summary>True while thumbnails are streaming in the background.</summary>
    public static bool Feeding => feedTask is { IsCompleted: false };

    /// <summary>
    /// Streams all thumbnails in one camera session, page on screen first. Runs only while nothing else
    /// uses the camera: scans, downloads and camera reads stop it first and it resumes after them.
    /// </summary>
    public static void StartFeed(Context c)
    {
        if (Running || Feeding || !Thumbs.Wanted || Thumbs.Complete) return;
        if (!System.Net.IPAddress.TryParse(Store.Host(c), out _)) return;
        feedCts = new CancellationTokenSource();
        var token = feedCts.Token;
        var inventory = Thumbs.Order;
        feedStop = false;
        Thumbs.Error = null;
        feedTask = Task.Run(async () => {
            // Right after another session the camera may still be closing it, so a first refusal is retried.
            for (int attempt = 1; ; attempt++) {
                try {
                    await Task.Delay(attempt == 1 ? 1000 : 3000, token);
                    if (feedStop) break;
                    CameraWifi.EnsureJoined(TimeSpan.FromSeconds(15));
                    using var route = new WifiRoute(c);
                    Open(c).ThumbnailFeed(inventory, list => { if (inventory == null) Thumbs.Reset(list); Notify(); },
                        () => feedStop ? null : Thumbs.Next(),
                        (entry, jpeg) => { Thumbs.Add(entry, jpeg); Mark(Reach.Online); Notify(); }, token);
                    break;
                } catch (Exception e) when (!token.IsCancellationRequested && !feedStop) {
                    Android.Util.Log.Debug("Beamly", $"Thumbnails attempt {attempt}: {e.GetType().Name}: {e.Message}");
                    if (e.Message.StartsWith("Card contents changed")) { Thumbs.Error = e.Message; Thumbs.Reset(null); break; }
                    if (attempt < 3) continue;
                    Thumbs.Error = e.Message;
                    if (Unreachable(e)) Mark(Reach.Offline);
                    break;
                } catch (Exception) {
                    break; // Stopped for another camera operation; it resumes afterwards.
                }
            }
            Notify();
        });
        Notify();
    }

    /// <summary>Asks the feed to close its session cleanly, cutting it off if it does not finish promptly.</summary>
    static async Task StopFeed()
    {
        if (feedTask is not { } task) return;
        feedStop = true;
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(8))) != task) feedCts?.Cancel();
        try { await task; } catch (Exception) { }
        feedTask = null;
        feedCts?.Dispose();
        feedCts = null;
    }

    /// <summary>Restarts thumbnails from scratch (another camera, or refresh on the Thumbs tab).</summary>
    public static async Task RestartFeed(Context c)
    {
        await StopFeed();
        Thumbs.Reset(null);
        Thumbs.Wanted = true;
        StartFeed(c);
    }

    /// <summary>
    /// Light check that the camera still answers, without a photo session. Skipped while the camera is in use:
    /// those operations update the dot themselves.
    /// </summary>
    public static async Task Check(Context c)
    {
        var host = Store.Host(c);
        if (Running || Feeding || !System.Net.IPAddress.TryParse(host, out _)) return;
        if (Connection != Reach.Online) { Mark(Reach.Checking); Notify(); }
        FoundCamera? found;
        try {
            found = await Task.Run(async () => {
                CameraWifi.EnsureJoined(TimeSpan.FromSeconds(15));
                using var route = new WifiRoute(c);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                return await CameraDiscovery.CheckAsync(host, timeout.Token);
            });
        } catch (Exception) { found = null; }
        bool ok = found != null;
        // The camera's description names its model, so the title shows it as soon as the camera answers.
        if (found != null && found.Model.Length > 0) CameraName = found.Model.StartsWith("Canon ") ? found.Model[6..] : found.Model;
        if (Running || Feeding) return;
        Mark(ok ? Reach.Online : Reach.Offline);
        Notify();
        if (ok) StartFeed(c);
    }

    /// <summary>Safe to format? over the latest scan; no camera connection needed.</summary>
    public static async Task CheckFormat(Context c)
    {
        var archive = Store.Archive(c);
        if (Running || archive == null) return;
        if (Rows.Length == 0 || RowsArchive != archive.Label) {
            Status = "Press Scan Camera, then check again.";
            Notify();
            return;
        }
        cts = new CancellationTokenSource();
        var token = cts.Token;
        Busy = true;
        Headline = "Checking archive…";
        Notify();
        try {
            var log = Store.Log(c).Read();
            var rows = Rows;
            var report = await Task.Run(() => FormatCheck.Run(rows, log, token, (done, count) => {
                if (done % 25 == 0 || done == count) { Status = $"Verifying {done:N0} of {count:N0}"; Notify(); }
            }, archive.Key, e => Content.Open(c, e)));
            NotSafe = report.NotSafe.Select(r => report.Changed.Contains(r) ? r with { Status = "Changed since download" } : r).ToArray();
            Summary = $"{report.HashVerified:N0} re-verified by SHA-256, {report.SizeOnly:N0} matched by name and size";
            if (report.Safe) {
                Headline = "Safe to format";
                Status = $"All {report.Files:N0} camera files are in the archive.";
            } else {
                Headline = report.Files == 0 ? "Nothing to check" : "Not safe to format";
                Status = report.Changed.Length > 0 ? $"{report.Changed.Length:N0} archive copies changed since download."
                    : NotSafe.Length == 1 ? Explain(NotSafe[0]) : $"{NotSafe.Length:N0} camera files are not safely archived.";
            }
        } catch (Exception e) {
            Headline = token.IsCancellationRequested ? "Check cancelled" : "Check stopped";
            Status = token.IsCancellationRequested ? "Nothing was changed." : e.Message;
        } finally {
            cts.Dispose();
            cts = null;
            Busy = false;
            Notify();
        }
    }

    /// <summary>Looks for the camera on the network; updates the saved address when the known camera is found.</summary>
    public static async Task<FoundCamera[]> Discover(Context c, bool all)
    {
        var wifi = (Android.Net.Wifi.WifiManager)c.ApplicationContext!.GetSystemService(Context.WifiService)!;
        var multicast = wifi.CreateMulticastLock("beamly-discovery")!;
        multicast.SetReferenceCounted(false);
        multicast.Acquire();
        try {
            using var route = new WifiRoute(c);
            var id = all ? null : Store.CameraId(c);
            var found = await CameraDiscovery.FindAsync(Store.Host(c), id, CancellationToken.None);
            if (!all && (found.FirstOrDefault(f => f.Id == id) ?? (id == null && found.Length == 1 ? found[0] : null)) is { } camera) {
                Store.SaveCamera(c, camera.Address, camera.Id);
                CameraName = camera.Model.StartsWith("Canon ") ? camera.Model[6..] : camera.Model;
                if (!Running) Mark(Reach.Online);
                Notify();
            }
            return found;
        } finally { multicast.Release(); }
    }
}
