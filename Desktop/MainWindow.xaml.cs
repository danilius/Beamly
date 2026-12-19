using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Beamly;

public partial class MainWindow : Window
{
    readonly string Settings;
    readonly Func<string, Guid, Camera> createCamera;
    string Config => Path.Combine(Settings, "desktop.txt");
    Result[] rows = [];
    string? comparedRoot, source;
    string host = "", root = "";
    CancellationTokenSource? operation;
    bool running => operation != null;
    bool closeWhenIdle;
    record SavedFile(DateTime SavedAt, Entry File, string Destination);
    readonly System.Collections.ObjectModel.ObservableCollection<SavedFile> history = [];
    const string ReviewFilter = "Needs review";
    bool copying;
    bool clockReadable;
    string modelName = "EOS camera";
    string cameraName { get => modelName; set { modelName = value; ModelLabel.Text = value; } }

    // "Canon EOS 80D" -> "EOS 80D" for the status line and dialogs.
    static string ShortName(string model)
    {
        model = model.Trim();
        return model.StartsWith("Canon ",StringComparison.OrdinalIgnoreCase) ? model[6..] : model.Length > 0 ? model : "EOS camera";
    }

    void ShowLink(string state) => Link.Text = $"{cameraName}   /   {state}";

    public MainWindow() : this(Inventory.Profile(),
        (address, id) => new Camera(address, id), CameraDiscovery.FindAsync) { }

    public MainWindow(string settings, Func<string, Guid, Camera> factory,
        Func<string?,Guid?,CancellationToken,Task<FoundCamera[]>>? discovery = null)
    {
        Settings = settings;
        createCamera = factory;
        discover = discovery;
        if (File.Exists(CameraKey) && Guid.TryParse(File.ReadAllText(CameraKey),out var key)) preferred = key;
        if (discover != null) Loaded += DiscoverOnLaunch;
        Closed += (_,_) => lifetime.Cancel();
        InitializeComponent();
        History.ItemsSource = history;
        HistoryCount.Text = "No downloads this session";
        // Tile a small, deterministic fine grain over the gunmetal panel.
        var grain = new byte[128 * 128];
        new Random(80).NextBytes(grain);
        Metal.Fill = new ImageBrush(BitmapSource.Create(128,128,96,96,PixelFormats.Gray8,null,grain,128)) {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0,0,128,128)
        };
        if (File.Exists(Config) && File.ReadAllLines(Config) is [var ip, var archive]) {
            host = ip;
            root = archive;
        }
        Closing += (_, e) => {
            if (!running) return;
            e.Cancel = closeWhenIdle = true;
            RequestCancel();
        };
        RefreshPath();
        Reset();
    }

    void Minimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Exit(object sender, RoutedEventArgs e) => Close();
    async void Toggle(object sender, RoutedEventArgs e)
    {
        bool expand = Details.Visibility != Visibility.Visible;
        SetExpanded(expand);
        if (!expand) return;
        DisplayTab(copying ? DownloadedTab : FilesTab);
        if (!running && comparedRoot == null && Actions.IsEnabled) await Run();
    }

    void DisplayTab(RadioButton tab)
    {
        tab.IsChecked = true;
        Gallery.Visibility = GalleryTools.Visibility = tab == ThumbTab ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = HistoryCount.Visibility = tab == DownloadedTab ? Visibility.Visible : Visibility.Collapsed;
        CameraPanel.Visibility = tab == CameraTab ? Visibility.Visible : Visibility.Collapsed;
        FilePanel.Visibility = tab == FilesTab ? Visibility.Visible : Visibility.Collapsed;
    }

    async void SwitchTab(object sender, RoutedEventArgs e)
    {
        var tab = (RadioButton)sender;
        DisplayTab(tab);
        if (running) return;
        if (tab == CameraTab) await EnsureBody();
        if (tab == ThumbTab && (Tiles.Children.Count == 0 || (!LoadingBackground && !PageReady(pageIndex)))) await LoadPage(pageIndex);
        if (tab == FilesTab && comparedRoot == null) await Run();
    }

    void SetExpanded(bool expand)
    {
        double y = Top;
        Details.Height = Math.Clamp(SystemParameters.WorkArea.Height - 450, 150, 390);
        Details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Content = expand ? "Details   ▴" : "Details   ▾";
        if (expand && y >= SystemParameters.WorkArea.Top && y < SystemParameters.WorkArea.Bottom)
            Top = Math.Max(SystemParameters.WorkArea.Top, Math.Min(y, SystemParameters.WorkArea.Bottom - 445 - Details.Height));
    }

    void RefreshPath()
    {
        Destination.Text = root.Length == 0 ? "Choose an archive folder" : root;
        Archive.Text = root;
        Host.Text = host;
        Link.ToolTip = host;
    }

    void Reset()
    {
        rows = [];
        comparedRoot = source = null;
        Summary.Text = Amount.Text = "";
        Headline.Text = "Ready to scan";
        Status.Text = "Download missing files or use Info to check how many need copying.";
        Table.ItemsSource = Filter.ItemsSource = null;
        ReviewButton.Visibility = Visibility.Collapsed;
        EmptyFiles.Visibility = Visibility.Visible;
        EmptyFiles.Text = "Press Info to scan the camera.";
        Busy.Value = 0;
        ShowLink("Standby");
        Lamp.Fill = Brushes.LightSlateGray;
    }

    void Edit(bool folder = false, bool settings = false)
    {
        RefreshPath();
        Preferences.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        Destination.Visibility = ChangePath.Visibility = folder ? Visibility.Collapsed : Visibility.Visible;
        Archive.Visibility = EditButtons.Visibility = folder ? Visibility.Visible : Visibility.Collapsed;
        Actions.IsEnabled = Details.IsEnabled = !folder && !settings;
        SettingsButton.IsEnabled = !folder;
        PathPanel.IsEnabled = !settings;
        if (folder) { Archive.Focus(); Archive.SelectAll(); }
        if (settings) {
            candidates = [];
            Choices.Visibility = Visibility.Collapsed;
            DiscoveryState.Text = "Discover a Canon EOS camera on this network or enter its address.";
            Host.Focus();
            Host.SelectAll();
        }
    }

    void Change(object sender, RoutedEventArgs e) => Edit(folder: true);
    void SettingsClick(object sender, RoutedEventArgs e) => Edit(settings: Preferences.Visibility != Visibility.Visible);
    void Keys(object sender, KeyEventArgs e)
    {
        if (running && e.Key == Key.Escape) { RequestCancel(); e.Handled = true; return; }
        if (running || Actions.IsEnabled) return;
        if (e.Key == Key.Escape) Edit();
        else if (e.Key == Key.Enter) {
            if (Archive.IsVisible) Commit(sender,e);
            else SaveHost(sender,e);
        } else return;
        e.Handled = true;
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Select archive folder" };
        if (Directory.Exists(Archive.Text)) picker.InitialDirectory = Archive.Text;
        if (picker.ShowDialog(this) == true) Archive.Text = picker.FolderName;
    }

    void Commit(object sender, RoutedEventArgs e) => SaveConfig(host, Archive.Text.Trim().Trim('"'));
    void SaveHost(object sender, RoutedEventArgs e) => SaveConfig(Host.Text.Trim(), root);
    void SaveConfig(string ip, string folder)
    {
        try {
            if ((Preferences.Visibility == Visibility.Visible || ip.Length > 0) && !IPAddress.TryParse(ip, out _)) throw new IOException("Enter the camera IP address.");
            if (Archive.Visibility == Visibility.Visible && !Directory.Exists(folder)) throw new IOException("Choose an existing archive folder.");
            if (folder.Length > 0) folder = Path.GetFullPath(folder);
            var savingHost = Preferences.Visibility == Visibility.Visible;
            var match = savingHost ? candidates.FirstOrDefault(c=>c.Address==ip) : null;
            var identity = match?.Id ?? (ip == host ? preferred : null);
            var oldRoot = root;
            root = folder;
            try { SetAddress(ip,identity); }
            catch { root = oldRoot; throw; }
            if (match == null) verifiedAt = Preferences.Visibility == Visibility.Visible ? DateTime.UtcNow : default;
            Edit();
            Reset();
            if (match != null) {
                cameraName = ShortName(match.Model);
                Lamp.Fill = Brushes.LightGreen;
                ShowLink("Found");
            }
            if (savingHost) StartBackground();
        } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Beamly"); }
    }

    void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Filter.SelectedItem is not string label) return;
        Table.ItemsSource = label switch {
            "All files" => rows,
            ReviewFilter => rows.Where(r => r.NeedsReview).ToArray(),
            NotSafeFilter => notSafe,
            _ => rows.Where(r => r.Status == label).ToArray()
        };
        if (Table.Items.Count > 0 && Table.IsVisible) Table.ScrollIntoView(Table.Items[0]);
    }

    void Review(object sender, RoutedEventArgs e) =>
        Filter.SelectedItem = Filter.SelectedItem as string == ReviewFilter ? "All files" : ReviewFilter;

    static string Explain(Result row)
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

    void RecordSaved(Entry file, string path)
    {
        history.Insert(0, new SavedFile(DateTime.Now,file,path));
        EmptyHistory.Visibility = Visibility.Collapsed;
        HistoryCount.Text = $"{history.Count:N0} saved this session";
        if (History.IsVisible) History.ScrollIntoView(history[0]);
    }

    DownloadLog Downloads => new(Path.Combine(Settings, "downloads.tsv"));

    /// <summary>Replaces the low-battery dialog in automated tests.</summary>
    public Func<BatteryCheck,bool>? ConfirmLowBattery { get; set; }

    bool AllowLowBattery(BatteryCheck check) => ConfirmLowBattery?.Invoke(check) ?? MessageBox.Show(this,
        $"The {cameraName} battery is at {check.Level}%.\n\nCopying {check.Files:N0} {(check.Files == 1 ? "file" : "files")} ({Size(check.Bytes)}) " +
        "over Wi-Fi can take a while, and the camera may switch off part-way. Completed files are kept and Download picks up the rest later.\n\nCopy anyway?",
        "Low camera battery", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    static string Size(double bytes) => bytes >= 1e9 ? $"{bytes / 1e9:0.##} GB" : $"{bytes / 1e6:0.##} MB";

    public void ShowRows(string folder, string origin, Result[] results)
    {
        rows = results.OrderByDescending(r => r.NeedsReview).ThenByDescending(r => r.Status == "Missing").ToArray();
        EmptyFiles.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyFiles.Text = "No files found on the camera.";
        comparedRoot = folder;
        source = origin;
        var missing = rows.Where(r => r.Status == "Missing").ToArray();
        int review = rows.Count(r => r.NeedsReview);
        Headline.Text = missing.Length switch { 0 => "No missing files", 1 => "1 file to copy", _ => $"{missing.Length:N0} files to copy" };
        Amount.Text = missing.Any(m => m.File.Size == null) ? "Size unknown" : Size(missing.Sum(m => m.File.Size ?? 0));
        Summary.Text = $"{rows.Length:N0} on camera     /     {rows.Count(r=>r.Status=="Match"):N0} matched     /     {rows.Count(r=>r.Status=="Canon metadata appended"):N0} with Canon metadata";
        Status.Text = review switch {
            0 => "No conflicts found.",
            1 => Explain(rows[0]),
            _ => $"{review:N0} files need review. Use the Needs review filter in Files."
        };
        ReviewButton.Visibility = review > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReviewButton.Content = $"Needs review ({review:N0})";
        var filters = new List<string> { "All files" };
        if (review > 0) filters.Add(ReviewFilter);
        Filter.ItemsSource = filters.Concat(rows.Select(r => r.Status).Distinct()).ToArray();
        Filter.SelectedIndex = 0;
        Table.ItemsSource = rows;
        if (rows.Length > 0 && Table.IsVisible) Table.ScrollIntoView(rows[0]);
    }

    async void Scan(object sender, RoutedEventArgs e)
    {
        SetExpanded(true);
        DisplayTab(FilesTab);
        await Run();
    }

    async void Missing(object sender, RoutedEventArgs e) => await Run(copy:true);
    async void Selected(object sender, RoutedEventArgs e)
    {
        bool gallery = ThumbTab.IsChecked == true;
        var selected = gallery ? chosen.ToArray() : Table.SelectedItems.Cast<Result>().Select(x => x.File).ToArray();
        if (selected.Length == 0 || (!gallery && (comparedRoot != root || source != host))) {
            Status.Text = "Select files in the current scan to save copies."; return;
        }
        var picker = new OpenFolderDialog { Title = "Save dated copies in this folder" };
        if (picker.ShowDialog(this) == true) await Run(true, selected:selected, destination:picker.FolderName);
    }

    void Cancel(object sender, RoutedEventArgs e) => RequestCancel();

    void RequestCancel()
    {
        if (operation == null || operation.IsCancellationRequested) return;
        CancelButton.IsEnabled = false;
        Model.Active = false;
        Headline.Text = "Cancelling…";
        Status.Text = "Finishing cleanup…";
        operation.Cancel();
    }

    void BeginOperation(CancellationTokenSource cts, bool rotate)
    {
        background?.Cancel();
        operation = cts;
        Model.Active = rotate;
        SettingsButton.IsEnabled = PathPanel.IsEnabled = DownloadButton.IsEnabled = InfoButton.IsEnabled = ThumbTab.IsEnabled = CameraTab.IsEnabled = RefreshCamera.IsEnabled = GalleryTools.IsEnabled = SaveRows.IsEnabled = SafeCheck.IsEnabled = SetClock.IsEnabled = false;
        DownloadButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        Busy.Value = 0;
        Busy.IsIndeterminate = true;
    }

    void EndOperation()
    {
        copying = false;
        operation = null;
        Model.Active = false;
        Busy.IsIndeterminate = false;
        CancelButton.Visibility = Visibility.Collapsed;
        DownloadButton.Visibility = Visibility.Visible;
        SettingsButton.IsEnabled = PathPanel.IsEnabled = DownloadButton.IsEnabled = InfoButton.IsEnabled = ThumbTab.IsEnabled = CameraTab.IsEnabled = RefreshCamera.IsEnabled = GalleryTools.IsEnabled = SaveRows.IsEnabled = SafeCheck.IsEnabled = true;
        SetClock.IsEnabled = clockReadable;
        if (closeWhenIdle) Dispatcher.BeginInvoke(Close);
    }

    async Task Run(bool copy=false, Entry[]? selected=null, string? destination=null)
    {
        if (running) return;
        if (selected == null && !Directory.Exists(root)) { Edit(folder:true); Status.Text = "Choose an existing archive folder and press OK."; return; }
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        BeginOperation(cts, true);
        if (comparedRoot == null) EmptyFiles.Text = "Reading camera inventory...";
        if (!copy) DisplayTab(FilesTab);
        Summary.Text = Amount.Text = "";
        Headline.Text = "Connecting…";
        ShowLink("Connecting");
        Lamp.Fill = Brushes.Orange;
        Status.Text = "Wake the camera and select Connect to smartphone.";
        var timer = new Stopwatch();
        int saved = 0, total = 0;
        bool success = false;
        bool declined = false;
        int? declinedLevel = null;
        var completed = new HashSet<Entry>();
        void Progress(string message)
        {
            if (!message.StartsWith("Reading object") && !message.StartsWith("Checking archive")) return;
            Dispatcher.Invoke(() => {
                if (token.IsCancellationRequested) return;
                Lamp.Fill = Brushes.LightGreen; ShowLink("Connected");
                Headline.Text = message.StartsWith("Reading") ? "Scanning camera…" : "Checking archive…";
                Status.Text = message;
            });
        }
        void Transfer(TransferProgress t) => Dispatcher.Invoke(() => {
            total = t.Count;
            if (token.IsCancellationRequested) return;
            if (!copying) {
                copying = true;
                DisplayTab(DownloadedTab);
            }
            timer.Start();
            double rate = t.Bytes / Math.Max(timer.Elapsed.TotalSeconds,.01);
            Busy.IsIndeterminate = false;
            Busy.Value = 100.0 * t.Bytes / t.Total;
            Amount.Text = $"{Busy.Value:0}%";
            Headline.Text = $"Copying {t.Index:N0} of {t.Count:N0}";
            Status.Text = $"{t.Name}    •    {Size(t.Bytes)} of {Size(t.Total)}";
            if (rate > 0) {
                var eta = TimeSpan.FromSeconds(Math.Min(86399,Math.Ceiling((t.Total-t.Bytes)/rate)));
                Summary.Text = $"{Size(rate)}/s     /     {t.Count-t.Index:N0} queued     /     {eta:hh\\:mm\\:ss} remaining";
            }
        });
        try {
            await ResolveAddress(token);
            var results = await Task.Run(() => {
                var camera = createCamera(host, Inventory.Identity(Settings));
                List<Entry> inventory = [];
                Result[]? comparison = null;
                if (!copy) inventory = camera.Scan(Progress, token);
                else camera.Batch(destination ?? root, files => {
                    inventory = files;
                    Progress("Checking archive for missing files…");
                    comparison = Inventory.Compare(files, selected != null && !Directory.Exists(root) ? null : Inventory.Local(root), token);
                    Dispatcher.Invoke(() => {
                        if (!token.IsCancellationRequested) ShowRows(root,host,comparison);
                    });
                    if (selected == null) {
                        return comparison.Where(r => r.Status == "Missing").Select(r => r.File);
                    }
                    static (string,DateOnly?,long?) Key(Entry f) => (f.Name,f.Captured,f.Size);
                    var keys = selected.Select(Key).ToHashSet();
                    var picked = files.Where(f=>keys.Contains(Key(f))).ToList();
                    if (keys.Count != selected.Length || !keys.SetEquals(picked.Select(Key)) || picked.Count != keys.Count)
                        throw new IOException("Camera files changed or ambiguous. Scan again.");
                    return picked;
                }, Progress, Transfer, token, (file,path,hash) => {
                    Downloads.Add(path,file.Size!.Value,hash);
                    saved++;
                    if (selected != null) completed.Add(file);
                    Dispatcher.Invoke(() => RecordSaved(file,path));
                }, check => {
                    if (!check.Low) return true;
                    declined = !Dispatcher.Invoke(() => AllowLowBattery(check));
                    if (declined) declinedLevel = check.Level;
                    return !declined;
                });
                if (saved == 0 && comparison != null) return comparison;
                Progress("Checking archive against the camera inventory…");
                return Inventory.Compare(inventory, selected != null && !Directory.Exists(root) ? null : Inventory.Local(root), token);
            });
            token.ThrowIfCancellationRequested();
            // Reuse this live inventory when opening the gallery. The camera still
            // checks the object metadata for each preview on the requested page.
            var ordered = results.Reverse().OrderByDescending(r => r.File.Captured).Select(r => r.File).ToList();
            if (galleryEntries == null || !galleryEntries.SequenceEqual(ordered)) {
                ClearGallery();
                galleryEntries = ordered;
                if (ThumbTab.IsChecked == true) DisplayTab(FilesTab);
            }
            ShowRows(root,host,results);
            if (declined) {
                Headline.Text = "Download not started";
                Status.Text = $"Camera battery is at {declinedLevel}%. Charge it, or press Download and choose Yes to copy anyway.";
            }
            if (saved > 0) {
                Headline.Text = $"{saved:N0} {(saved == 1 ? "file" : "files")} saved";
                Amount.Text = "";
                Busy.Value = 100;
            }
            success = true;
            ShowLink("Session complete");
            Lamp.Fill = Brushes.LightGreen;
        } catch(Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or IOException or ObjectDisposedException or System.Net.Sockets.SocketException) {
            Reset();
            Headline.Text = "Cancelled";
            Status.Text = total > 0 ? $"{saved} of {total} files saved. Completed files kept." : "Scan cancelled. No files copied.";
            Summary.Text = selected != null ? "Select remaining files to retry." : "Download skips files already saved.";
        } catch(Exception ex) {
            Reset();
            Headline.Text = copy ? "Download stopped" : "Scan stopped";
            Lamp.Fill = Brushes.Coral;
            verifiedAt = default;
            ShowLink(total > 0 && ex is IOException ? "Transfer stopped" : "Check connection");
            Status.Text = ex.GetBaseException().Message;
            Summary.Text = "Check the archive and wake the camera before retrying.";
        } finally {
            if (selected != null && ThumbTab.IsChecked == true && completed.Count > 0) {
                chosen.RemoveWhere(item => completed.Any(done =>
                    done.Name == item.Name && done.Size == item.Size && done.Captured == item.Captured));
                if (galleryEntries != null) RenderPage(pageIndex);
            }
            EndOperation();
            if (success) StartBackground();
        }
    }
}

