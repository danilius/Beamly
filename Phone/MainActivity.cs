using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Beamly;
using Beamly.Phone;
using Color = Android.Graphics.Color;
using CameraResult = Beamly.Result;

// Cameras describe themselves over plain HTTP on the local network, which Android blocks by default.
[assembly: Application(Label = "Beamly", UsesCleartextTraffic = true)]
[assembly: UsesPermission(Android.Manifest.Permission.Internet)]
[assembly: UsesPermission(Android.Manifest.Permission.AccessNetworkState)]
[assembly: UsesPermission(Android.Manifest.Permission.ChangeNetworkState)]
[assembly: UsesPermission(Android.Manifest.Permission.AccessWifiState)]
[assembly: UsesPermission(Android.Manifest.Permission.ChangeWifiMulticastState)]
[assembly: UsesPermission(Android.Manifest.Permission.WakeLock)]
[assembly: UsesPermission(Android.Manifest.Permission.ForegroundService)]
[assembly: UsesPermission("android.permission.FOREGROUND_SERVICE_DATA_SYNC")]
[assembly: UsesPermission("android.permission.POST_NOTIFICATIONS")]
// Gallery: Android 8 and 9 write Pictures/Beamly directly; later versions read existing gallery files to compare.
[assembly: UsesPermission(Android.Manifest.Permission.WriteExternalStorage, MaxSdkVersion = 28)]
[assembly: UsesPermission(Android.Manifest.Permission.ReadExternalStorage, MaxSdkVersion = 32)]
[assembly: UsesPermission("android.permission.READ_MEDIA_IMAGES")]
[assembly: UsesPermission("android.permission.READ_MEDIA_VIDEO")]

namespace Beamly.Phone;

enum Screen { Main, Files, Thumbs, Saved, Camera, Settings }

[Activity(Label = "Beamly", MainLauncher = true, Theme = "@android:style/Theme.Material.NoActionBar",
    LaunchMode = LaunchMode.SingleTop, ScreenOrientation = ScreenOrientation.Portrait,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize)]
public class MainActivity : Activity
{
    const int PickFolder = 1;
    Screen screen = Screen.Main;
    FrameLayout content = null!;
    LinearLayout bar = null!;
    TextView title = null!, link = null!, lamp = null!, back = null!;
    View logo = null!;
    readonly Dictionary<Screen, SlantTab> tabs = [];
    AlertDialog? question;

    // Main screen.
    Wireframe camera = null!;
    TextView destination = null!, headline = null!, amount = null!, status = null!, summary = null!;
    Meter divider = null!;
    Button download = null!, info = null!;

    // Other screens: rebuilt when shown, refreshed from Work while visible.
    Action? refresh;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        CameraDiscovery.Log = message => Android.Util.Log.Debug("Beamly", message);
        CameraWifi.Changed += CameraWifiChanged;
        Window!.SetStatusBarColor(Look.Bar);
        Window.SetNavigationBarColor(Look.Page);
        var root = Look.Column(this);
        root.SetBackgroundColor(Look.Page);
        root.SetOnApplyWindowInsetsListener(new Insets());
        bar = TitleBar();
        root.AddView(bar);
        content = new FrameLayout(this);
        root.AddView(content, new LinearLayout.LayoutParams(-1, 0, 1));
        SetContentView(root);
        // Android 13+ routes back through callbacks (TrackBack); from Android 16 OnBackPressed is no longer called.
        Show(Screen.Main);
        AskPermissions();
        _ = Discover();
    }

    protected override void OnDestroy()
    {
        CameraWifi.Changed -= CameraWifiChanged;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        Work.Changed += Changed;
        Refresh();
        ScheduleCheck(0);
    }

    protected override void OnPause()
    {
        Work.Changed -= Changed;
        checks.RemoveCallbacksAndMessages(null);
        base.OnPause();
    }

    // Transfers report progress many times a second; redraw at most ten times a second so the screen stays responsive.
    int redrawPending;
    void Changed()
    {
        if (Interlocked.Exchange(ref redrawPending, 1) == 1) return;
        checks.PostDelayed(() => { Interlocked.Exchange(ref redrawPending, 0); Refresh(); }, 100);
    }

    // Confirms now and then that the camera still answers; the interval is set in Settings.
    readonly Handler checks = new(Looper.MainLooper!);
    void ScheduleCheck(long delay)
    {
        checks.RemoveCallbacksAndMessages(checkToken);
        checks.PostAtTime(async () => {
            await Work.Check(this);
            int minutes = Store.CheckMinutes(this);
            if (minutes > 0) ScheduleCheck(minutes * 60_000L);
        }, checkToken, SystemClock.UptimeMillis() + delay);
    }
    readonly Java.Lang.Object checkToken = new Java.Lang.String("check");

    sealed class Back(Action go) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => go();
    }

    Back? backHandler;
    Back backCallback => backHandler ??= new Back(() => Show(Screen.Main));

    // Only intercept back away from the main screen, so back on the main screen leaves the app as usual.
    void TrackBack(bool sub)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(backCallback);
        if (sub) OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, backCallback);
    }

#pragma warning disable CA1422, CS0672
    public override void OnBackPressed()
    {
        if (screen != Screen.Main) Show(Screen.Main);
        else base.OnBackPressed();
    }
#pragma warning restore CA1422, CS0672

    async Task Discover()
    {
        try { await Work.Discover(this, false); }
        catch (Exception) { /* Manual address still works. */ }
    }

    void AskPermissions()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.M) return;
        var wanted = new List<string>();
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
            wanted.AddRange(["android.permission.POST_NOTIFICATIONS", "android.permission.READ_MEDIA_IMAGES", "android.permission.READ_MEDIA_VIDEO"]);
        else if (Build.VERSION.SdkInt >= BuildVersionCodes.Q) wanted.Add(Android.Manifest.Permission.ReadExternalStorage);
        else wanted.Add(Android.Manifest.Permission.WriteExternalStorage);
        var missing = wanted.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        if (missing.Length > 0) RequestPermissions(missing, 2);
    }

    // ---------- Title bar and tabs ----------

    LinearLayout TitleBar()
    {
        var row = Look.Row(this).Pad(12, 10, 10, 8);
        row.SetBackgroundColor(Look.Bar);
        row.SetGravity(GravityFlags.CenterVertical);
        logo = new Aperture(this) { LayoutParameters = new LinearLayout.LayoutParams(this.Dp(22), this.Dp(22)) };
        row.AddView(logo);
        back = Look.Text(this, "‹", 39, Look.Bright, heading: true);
        back.TextScaleX = 2;
        back.SetIncludeFontPadding(false);
        back.Gravity = GravityFlags.Center;
        back.SetMinWidth(this.Dp(48));
        back.Click += (_, _) => Show(Screen.Main);
        back.Visibility = ViewStates.Gone;
        row.AddView(back);
        var rule = new View(this);
        rule.SetBackgroundColor(Color.ParseColor("#4B5660"));
        row.AddView(rule, new LinearLayout.LayoutParams(this.Dp(1), this.Dp(18)) { LeftMargin = this.Dp(10), RightMargin = this.Dp(10) });
        title = Look.Text(this, "BEAMLY", 18, Look.Bright, heading: true);
        title.LetterSpacing = .06f;
        row.AddView(title);
        // Lamp and status share the space left of the gear; the status shortens rather than push the gear off screen.
        var state = Look.Row(this);
        state.SetGravity(GravityFlags.End | GravityFlags.CenterVertical);
        lamp = Look.Text(this, "●", 11, Look.Idle);
        state.AddView(lamp);
        link = Look.Text(this, "", 12);
        link.SetSingleLine();
        link.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        state.AddView(link.Margins(5, 0, 8, 0, wrap: true));
        row.AddView(state, new LinearLayout.LayoutParams(0, -2, 1) { LeftMargin = this.Dp(8) });
        var gear = Look.Text(this, "⚙", 40, Look.Fore);
        gear.SetIncludeFontPadding(false);
        gear.Gravity = GravityFlags.Center;
        gear.SetMinWidth(this.Dp(52));
        gear.SetMinHeight(this.Dp(52));
        gear.Click += (_, _) => Show(screen == Screen.Settings ? Screen.Main : Screen.Settings);
        row.AddView(gear);
        return row;
    }

    LinearLayout Tabs()
    {
        var row = Look.Row(this).Pad(10, 0, 10, 0);
        tabs.Clear();
        foreach (var (target, label) in new[] { (Screen.Files, "Files"), (Screen.Thumbs, "Thumbs"), (Screen.Saved, "Saved"), (Screen.Camera, "Camera") }) {
            var tab = new SlantTab(this, label) { Selected = target == screen };
            tab.Click += (_, _) => Show(target);
            row.AddView(tab, new LinearLayout.LayoutParams(0, -2, 1) { RightMargin = this.Dp(3) });
            tabs[target] = tab;
        }
        return row;
    }

    LinearLayout Footer(string text)
    {
        var row = Look.Row(this).Pad(12, 8, 12, 10);
        row.SetGravity(GravityFlags.CenterVertical);
        summary = Look.Text(this, text, 12, Look.Muted);
        summary.SetSingleLine();
        summary.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        row.AddView(summary, new LinearLayout.LayoutParams(0, -2, 1) { RightMargin = this.Dp(8) });
        row.AddView(Look.Hazard(this, 5));
        return row;
    }

    void Show(Screen next)
    {
        if (Work.Running && next == Screen.Settings) return;
        screen = next;
        content.RemoveAllViews();
        refresh = null;
        bool main = next == Screen.Main;
        TrackBack(!main);
        logo.Visibility = main ? ViewStates.Visible : ViewStates.Gone;
        back.Visibility = main ? ViewStates.Gone : ViewStates.Visible;
        title.Text = next switch {
            Screen.Main => "BEAMLY", Screen.Thumbs => "THUMBNAILS", Screen.Saved => "DOWNLOADED", _ => next.ToString().ToUpperInvariant()
        };
        content.AddView(next switch {
            Screen.Main => MainScreen(),
            Screen.Files => FilesScreen(),
            Screen.Thumbs => ThumbsScreen(),
            Screen.Saved => SavedScreen(),
            Screen.Camera => CameraScreen(),
            _ => SettingsScreen()
        });
        Refresh();
        if (next == Screen.Camera && Work.Body == null && !Work.Running) _ = Work.ReadBody(this);
        if (next == Screen.Thumbs) { Thumbs.Wanted = true; Work.StartFeed(this); }
    }

    void Refresh()
    {
        link.Text = Work.CameraName;
        lamp.SetTextColor(Work.Lamp);
        if (screen == Screen.Main) {
            camera.Active = Work.Busy;
            camera.Model = Work.CameraName;
            destination.Text = Store.Archive(this)?.Label ?? "Choose an archive";
            headline.Text = Work.Headline;
            status.Text = Work.Status;
            amount.Text = Work.Amount;
            divider.Value = Work.Copying ? Work.Progress : 0;
            summary.Text = Work.Summary;
            download.Text = Work.Running ? "✕  Cancel" : "⤓  Download";
            Look.Enable(info, !Work.Running);
        }
        foreach (var tab in tabs.Values) Look.Enable(tab, !Work.Running || tab.Selected || tab == tabs.GetValueOrDefault(Screen.Saved));
        refresh?.Invoke();
        if (Work.Question is { } check && question == null) AskBattery(check);
        if (Work.Question == null && question != null) { question.Dismiss(); question = null; }
    }

    void AskBattery(BatteryCheck check)
    {
        question = new AlertDialog.Builder(this)
            .SetTitle("Low camera battery")!
            .SetMessage($"The {Work.CameraName} battery is at {check.Level}%.\n\nCopying {check.Files:N0} " +
                $"{(check.Files == 1 ? "file" : "files")} ({check.Bytes / 1e6:N0} MB) over Wi-Fi can take a while, and the camera may switch off " +
                "part-way. Completed files are kept and Download picks up the rest later.")!
            .SetPositiveButton("Copy anyway", (_, _) => { question = null; Work.Answer(true); })!
            .SetNegativeButton("Not now", (_, _) => { question = null; Work.Answer(false); })!
            .SetCancelable(false)!
            .Show();
    }

    // ---------- Main ----------

    View MainScreen()
    {
        var page = Look.Column(this);
        page.AddView(Look.Hazard(this).Pad(12, 2, 0, 0));
        var panel = Look.Column(this).Pad(14, 14, 14, 14);
        panel.Background = new PanelDrawable(this);
        camera = new Wireframe(this);
        panel.AddView(camera, new LinearLayout.LayoutParams(-1, 0, 1));
        panel.AddView(Look.Caption(this, "Archive destination").Margins(0, 8, 0, 0));
        var place = Look.Row(this);
        place.SetGravity(GravityFlags.CenterVertical);
        place.AddView(new Folder(this), new LinearLayout.LayoutParams(this.Dp(26), this.Dp(22)));
        destination = Look.Text(this, "", 14, Look.Bright);
        destination.SetSingleLine();
        destination.Ellipsize = Android.Text.TextUtils.TruncateAt.Start;
        place.AddView(destination.Margins(10, 0, 8, 0));
        destination.LayoutParameters = Look.Weight();
        ((LinearLayout.LayoutParams)destination.LayoutParameters).LeftMargin = this.Dp(10);
        var change = Look.Secondary(this, "Change", 13, Color.ParseColor("#6B7682")).Pad(10, 4, 10, 4);
        change.Click += (_, _) => ChooseDestination();
        place.AddView(change);
        panel.AddView(place.Margins(0, 4, 0, 0));
        panel.AddView(Look.Rule(this, Look.Amber, 2, 80).Margins(0, 8, 0, 0));
        panel.AddView(Look.Rule(this, Look.Divider, 1));
        var top = Look.Row(this);
        top.SetGravity(GravityFlags.Bottom);
        headline = Look.Text(this, "", 24, Look.Bright, heading: true);
        top.AddView(headline, Look.Weight());
        amount = Look.Text(this, "", 18, Look.Amber, heading: true);
        top.AddView(amount);
        panel.AddView(top.Margins(0, 8, 0, 0));
        status = Look.Text(this, "", 12, Color.ParseColor("#C3CCD5"));
        status.SetMaxLines(2);
        panel.AddView(status);
        divider = new Meter(this, 3);
        panel.AddView(divider.Margins(0, 10, 0, 10));
        download = Look.Primary(this, "⤓  Download");
        download.Click += (_, _) => { if (Work.Running) Work.Cancel(); else _ = Work.Scan(this, true); };
        panel.AddView(download, new LinearLayout.LayoutParams(-1, this.Dp(58)));
        info = Look.Secondary(this, "⟳  Scan Camera", 17);
        info.Click += (_, _) => _ = Work.Scan(this, false);
        panel.AddView(info.Margins(0, 8, 0, 0));
        info.LayoutParameters!.Height = this.Dp(52);
        page.AddView(panel.Margins(10, 4, 10, 0));
        panel.LayoutParameters = new LinearLayout.LayoutParams(-1, 0, 1) { LeftMargin = this.Dp(10), RightMargin = this.Dp(10), TopMargin = this.Dp(4) };
        page.AddView(Footer(Work.Summary));
        page.AddView(Tabs().Pad(10, 0, 10, 12));
        return page;
    }

    void ChooseDestination()
    {
        if (Work.Running) return;
        new AlertDialog.Builder(this)
            .SetTitle("Archive destination")!
            .SetItems(["Phone gallery (Pictures/Beamly)", "Choose folder…"], (_, e) => {
                if (e.Which == 0) { Store.SaveDestination(this, true); AskPermissions(); Refresh(); }
                else StartActivityForResult(new Intent(Intent.ActionOpenDocumentTree).AddFlags(
                    ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission), PickFolder);
            })!
            .Show();
    }

    protected override void OnActivityResult(int requestCode, Android.App.Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != PickFolder || resultCode != Android.App.Result.Ok || data?.Data is not { } tree) return;
        // Keep write access across restarts.
        ContentResolver!.TakePersistableUriPermission(tree, ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        Store.SaveDestination(this, false, tree.ToString());
        Work.Rows = [];
        Refresh();
    }

    // ---------- Files ----------

    View FilesScreen()
    {
        var page = Look.Column(this);
        page.AddView(Tabs().Pad(10, 10, 10, 0));
        var tools = Look.Row(this).Pad(10, 10, 10, 0);
        tools.SetGravity(GravityFlags.CenterVertical);
        const string all = "All files", review = "Needs review", unsafeLabel = "Not safe to format";
        var filters = new List<string> { all };
        if (Work.Rows.Any(r => r.NeedsReview)) filters.Add(review);
        if (Work.NotSafe.Length > 0) filters.Add(unsafeLabel);
        filters.AddRange(Work.Rows.Select(r => r.Status).Distinct());
        var filter = new Spinner(this) { Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerDropDownItem, filters) };
        filter.Background = new ChamferDrawable(this, Look.Steel, Color.ParseColor("#6B7682"), 0);
        tools.AddView(filter, Look.Weight(1, this.Dp(36)));
        var reviewButton = Look.Secondary(this, $"Needs review ({Work.Rows.Count(r => r.NeedsReview)})", 12, Color.ParseColor("#8A6A44")).Pad(8, 4, 8, 4);
        reviewButton.SetTextColor(Color.ParseColor("#FFB052"));
        reviewButton.Visibility = Work.Rows.Any(r => r.NeedsReview) ? ViewStates.Visible : ViewStates.Gone;
        reviewButton.Click += (_, _) => filter.SetSelection(filters.IndexOf(review));
        tools.AddView(reviewButton.Margins(6, 0, 0, 0, wrap: true));
        page.AddView(tools);

        var header = Look.Row(this).Pad(8, 6, 8, 6);
        header.SetBackgroundColor(Look.Header);
        var left = Look.Text(this, "STATUS / FILE", 11, Look.Bright, heading: true);
        header.AddView(left, Look.Weight());
        header.AddView(Look.Text(this, "CAMERA / LOCAL", 11, Look.Bright, heading: true));
        page.AddView(header.Margins(10, 8, 10, 0));
        var chosen = new HashSet<CameraResult>();
        var adapter = new RowAdapter(this, chosen);
        var list = new ListView(this) { Adapter = adapter, Divider = null, ChoiceMode = ChoiceMode.None };
        list.SetBackgroundColor(Look.RowA);
        page.AddView(list, new LinearLayout.LayoutParams(-1, 0, 1) { LeftMargin = this.Dp(10), RightMargin = this.Dp(10) });
        var empty = Look.Text(this, "Press Scan Camera to read the camera.", 13, Look.Muted);
        empty.Gravity = GravityFlags.Center;
        page.AddView(empty.Pad(0, 12, 0, 0));

        var actions = Look.Row(this).Pad(10, 10, 10, 4);
        var check = Look.Secondary(this, "Safe to format?", 13);
        check.Click += (_, _) => _ = Work.CheckFormat(this);
        actions.AddView(check, Look.Weight(1, this.Dp(44)));
        var save = Look.Secondary(this, "Download selected", 13);
        save.Click += (_, _) => {
            if (chosen.Count == 0) { Toast.MakeText(this, "Tap files to select them first.", ToastLength.Short)!.Show(); return; }
            var files = chosen.Select(r => r.File).ToArray();
            chosen.Clear();
            Show(Screen.Main);
            _ = Work.Scan(this, true, files);
        };
        actions.AddView(save, new LinearLayout.LayoutParams(0, this.Dp(44), 1) { LeftMargin = this.Dp(6) });
        page.AddView(actions);
        page.AddView(Footer(""));

        void Apply()
        {
            var label = filter.SelectedItem?.ToString() ?? all;
            adapter.Rows = label switch {
                all => Work.Rows,
                review => Work.Rows.Where(r => r.NeedsReview).ToArray(),
                unsafeLabel => Work.NotSafe,
                _ => Work.Rows.Where(r => r.Status == label).ToArray()
            };
            empty.Visibility = Work.Rows.Length == 0 ? ViewStates.Visible : ViewStates.Gone;
        }
        filter.ItemSelected += (_, _) => Apply();
        list.ItemClick += (_, e) => {
            var row = adapter[e.Position];
            if (!chosen.Remove(row)) chosen.Add(row);
            save.Text = chosen.Count > 0 ? $"Download ({chosen.Count})" : "Download selected";
            adapter.NotifyDataSetChanged();
        };
        string? shown = null;
        refresh = () => {
            summary.Text = Work.Running || Work.NotSafe.Length > 0 || Work.Headline.Contains("format") ? $"{Work.Headline} / {Work.Status}" : Work.Summary;
            Look.Enable(check, !Work.Running);
            Look.Enable(save, !Work.Running);
            var key = $"{Work.Rows.Length}/{Work.NotSafe.Length}/{Work.RowsArchive}";
            if (key == shown) return;
            // New scan or format check: rebuild so the filter list matches the new rows.
            if (shown != null) { Show(Screen.Files); return; }
            shown = key;
            if (Work.NotSafe.Length > 0) filter.SetSelection(filters.IndexOf(unsafeLabel));
            Apply();
        };
        return page;
    }

    sealed class RowAdapter(Context context, HashSet<CameraResult> chosen) : BaseAdapter<CameraResult>
    {
        CameraResult[] rows = [];
        public CameraResult[] Rows { set { rows = value; NotifyDataSetChanged(); } }
        public override int Count => rows.Length;
        public override CameraResult this[int position] => rows[position];
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var row = rows[position];
            bool flagged = row.NeedsReview;
            Color main = flagged ? Look.AmberText : Look.Fore, sub = flagged ? Look.AmberText : Look.Muted;
            var line = Look.Row(context).Pad(8, 6, 8, 6);
            line.SetBackgroundColor(chosen.Contains(row) ? Color.ParseColor("#3C3424") : position % 2 == 0 ? Look.RowA : Look.RowB);
            var left = Look.Column(context);
            left.AddView(Look.Text(context, row.Status, 13, main));
            left.AddView(Look.Text(context, $"{row.File.Name}   {(row.File.Captured.HasValue ? row.File.DateFolder : "")}", 12, sub));
            line.AddView(left, Look.Weight());
            var right = Look.Column(context);
            right.SetGravity(GravityFlags.End);
            right.AddView(Look.Text(context, row.File.Size?.ToString("N0") ?? "?", 12, sub));
            right.AddView(Look.Text(context, row.Locations.FirstOrDefault()?.Size?.ToString("N0") ?? "—", 12, sub));
            line.AddView(right);
            return line;
        }
    }

    // ---------- Thumbnails ----------

    readonly HashSet<Entry> picked = [];

    // One long grid. The background feed fetches from the first tile on screen onwards, so wherever the user
    // scrolls to fills in next; tiles still on their way show a spinner.
    View ThumbsScreen()
    {
        int shownLoaded = -1;
        var page = Look.Column(this);
        page.AddView(Tabs().Pad(10, 10, 10, 0));
        var tools = Look.Row(this).Pad(12, 10, 12, 0);
        tools.SetGravity(GravityFlags.CenterVertical);
        var reload = Look.Text(this, "⟳", 24, Look.Fore);
        reload.Click += (_, _) => { if (Work.Running) return; picked.Clear(); _ = Work.RestartFeed(this); };
        tools.AddView(reload);
        var label = Look.Text(this, "", 14);
        tools.AddView(label.Margins(16, 0, 0, 0, wrap: true));
        tools.AddView(Look.Spacer(this));
        var clear = Look.Text(this, "Clear", 14);
        tools.AddView(clear);
        page.AddView(tools);
        var grid = new GridView(this) { NumColumns = 3, FastScrollEnabled = true };
        grid.SetHorizontalSpacing(this.Dp(6));
        grid.SetVerticalSpacing(this.Dp(6));
        grid.SetPadding(this.Dp(10), this.Dp(10), this.Dp(10), this.Dp(10));
        grid.SetClipToPadding(false);
        var tiles = new TileAdapter(this, picked);
        grid.Adapter = tiles;
        grid.Scroll += (_, e) => Thumbs.Focus = e.FirstVisibleItem;
        page.AddView(grid, new LinearLayout.LayoutParams(-1, 0, 1));
        var get = Look.Primary(this, "Download selected");
        get.TextSize = 16;
        get.Click += (_, _) => {
            if (picked.Count == 0 || Work.Running) return;
            var files = picked.ToArray();
            picked.Clear();
            Show(Screen.Main);
            _ = Work.Scan(this, true, files);
        };
        page.AddView(get.Margins(10, 0, 10, 0));
        get.LayoutParameters!.Height = this.Dp(48);
        page.AddView(Footer(""));
        void Picked()
        {
            get.Text = picked.Count > 0 ? $"Download ({picked.Count})" : "Download selected";
            Look.Enable(get, picked.Count > 0 && !Work.Running);
            tiles.NotifyDataSetChanged();
        }
        clear.Click += (_, _) => { picked.Clear(); Picked(); };
        grid.ItemClick += (_, e) => {
            var entry = tiles[e.Position];
            if (!picked.Remove(entry)) picked.Add(entry);
            Picked();
        };
        refresh = () => {
            var order = Thumbs.Order;
            int loaded = Thumbs.Loaded, total = order?.Count ?? 0;
            label.Text = total == 0 ? (Work.Feeding ? "Reading files…" : "No previews") : $"{total:N0} photos";
            get.Text = picked.Count > 0 ? $"Download ({picked.Count})" : "Download selected";
            Look.Enable(get, picked.Count > 0 && !Work.Running);
            summary.Text = Thumbs.Error is { } error ? $"Previews stopped: {error}"
                : total > 0 && loaded < total ? $"Loading previews {loaded:N0} of {total:N0}"
                : Work.Running ? "Previews resume after the camera is free."
                : total > 0 ? $"{total:N0} previews" : "";
            // Rebind visible tiles only when the list or the received thumbnails changed.
            if (!ReferenceEquals(order, tiles.Items)) { tiles.Items = order ?? []; shownLoaded = loaded; }
            else if (loaded != shownLoaded) { shownLoaded = loaded; tiles.NotifyDataSetChanged(); }
        };
        return page;
    }

    /// <summary>Grid tiles reused as the user scrolls; decoded images are kept for the most recent tiles only.</summary>
    sealed class TileAdapter(Context context, HashSet<Entry> picked) : BaseAdapter<Entry>
    {
        const int Keep = 120;
        IReadOnlyList<Entry> items = [];
        readonly Dictionary<Entry, Bitmap?> decoded = [];
        readonly Queue<Entry> age = new();
        static readonly Color Edge = Color.ParseColor("#5A6470"), Fill = Color.ParseColor("#1B2026");

        public IReadOnlyList<Entry> Items
        {
            get => items;
            set { items = value; decoded.Clear(); age.Clear(); NotifyDataSetChanged(); }
        }
        public override int Count => items.Count;
        public override Entry this[int position] => items[position];
        public override long GetItemId(int position) => position;
        public override bool HasStableIds => true;

        Bitmap? Decode(Entry entry, byte[] jpeg)
        {
            if (decoded.TryGetValue(entry, out var image)) return image;
            image = BitmapFactory.DecodeByteArray(jpeg, 0, jpeg.Length);
            decoded[entry] = image;
            age.Enqueue(entry);
            while (age.Count > Keep) decoded.Remove(age.Dequeue());
            return image;
        }

        sealed class Holder : Java.Lang.Object
        {
            public required LinearLayout Tile;
            public required TextView Box, Marks, Name, None;
            public required ImageView Picture;
            public required ProgressBar Spinner;
        }

        Holder Create()
        {
            var tile = Look.Column(context).Pad(6, 6, 6, 6);
            var top = Look.Row(context);
            var box = Look.Text(context, "☐", 16, Look.Fore);
            top.AddView(box, Look.Weight());
            var marks = Look.Hazard(context, 3, Look.Dim);
            top.AddView(marks);
            tile.AddView(top);
            var frame = new FrameLayout(context);
            frame.SetBackgroundColor(Look.Page);
            tile.AddView(frame, new LinearLayout.LayoutParams(-1, context.Dp(70)));
            var picture = new ImageView(context);
            picture.SetScaleType(ImageView.ScaleType.CenterCrop);
            frame.AddView(picture, new FrameLayout.LayoutParams(-1, -1));
            var spinner = new ProgressBar(context) { Indeterminate = true };
            spinner.IndeterminateTintList = Android.Content.Res.ColorStateList.ValueOf(Look.Amber);
            frame.AddView(spinner, new FrameLayout.LayoutParams(context.Dp(26), context.Dp(26), GravityFlags.Center));
            var none = Look.Text(context, "No preview", 11, Look.Muted);
            none.Gravity = GravityFlags.Center;
            frame.AddView(none, new FrameLayout.LayoutParams(-1, -1));
            var name = Look.Text(context, "", 11, Look.Fore);
            name.Gravity = GravityFlags.Center;
            name.SetSingleLine();
            tile.AddView(name.Margins(0, 4, 0, 0));
            var holder = new Holder { Tile = tile, Box = box, Marks = marks, Name = name, None = none, Picture = picture, Spinner = spinner };
            tile.Tag = holder;
            return holder;
        }

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var holder = convertView?.Tag as Holder ?? Create();
            var entry = items[position];
            bool on = picked.Contains(entry);
            holder.Tile.Background = new ChamferDrawable(context, Fill, on ? Look.Amber : Edge);
            holder.Box.Text = on ? "☑" : "☐";
            holder.Box.SetTextColor(on ? Look.Amber : Look.Fore);
            holder.Marks.SetTextColor(on ? Look.Amber : Look.Dim);
            holder.Name.Text = entry.Name;
            holder.Name.SetTextColor(on ? Look.AmberText : Look.Fore);
            bool arrived = Thumbs.TryGet(entry, out var jpeg);
            var image = arrived && jpeg != null ? Decode(entry, jpeg) : null;
            holder.Picture.SetImageBitmap(image);
            holder.Picture.Visibility = image != null ? ViewStates.Visible : ViewStates.Gone;
            holder.Spinner.Visibility = arrived ? ViewStates.Gone : ViewStates.Visible;
            holder.None.Visibility = arrived && image == null ? ViewStates.Visible : ViewStates.Gone;
            return holder.Tile;
        }
    }

    // ---------- Downloaded ----------

    View SavedScreen()
    {
        var page = Look.Column(this);
        page.AddView(Tabs().Pad(10, 10, 10, 0));
        var list = new ListView(this) { Divider = null };
        page.AddView(list, new LinearLayout.LayoutParams(-1, 0, 1) { TopMargin = this.Dp(10), LeftMargin = this.Dp(10), RightMargin = this.Dp(10) });
        var empty = Look.Text(this, "Completed downloads will appear here.", 13, Look.Muted);
        empty.Gravity = GravityFlags.Center;
        page.AddView(empty.Pad(0, 0, 0, 20));
        page.AddView(Footer(""));
        int shown = -1;
        refresh = () => {
            List<Saved> items;
            lock (Work.History) items = Work.History.ToList();
            summary.Text = items.Count == 0 ? "No downloads this session" : $"{items.Count:N0} saved this session";
            empty.Visibility = items.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
            if (items.Count == shown) return;
            shown = items.Count;
            list.Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleListItem1,
                items.Select(s => $"{s.At:HH:mm:ss}   {s.File.Name}   {s.File.Size:N0} bytes\n{s.Location}").ToArray());
        };
        list.SetBackgroundColor(Look.RowA);
        return page;
    }

    // ---------- Camera ----------

    View CameraScreen()
    {
        var page = Look.Column(this);
        page.AddView(Tabs().Pad(10, 10, 10, 0));
        var scroll = new ScrollView(this);
        var body = Look.Column(this).Pad(10, 10, 10, 10);
        scroll.AddView(body);
        page.AddView(scroll, new LinearLayout.LayoutParams(-1, 0, 1));
        var head = Look.Row(this);
        head.SetGravity(GravityFlags.CenterVertical);
        var state = Look.Text(this, "Reading camera information over Wi-Fi", 12, Color.ParseColor("#CBD4DB"));
        head.AddView(state, Look.Weight());
        var reread = Look.Secondary(this, "Refresh camera", 13).Pad(10, 6, 10, 6);
        reread.Click += (_, _) => _ = Work.ReadBody(this);
        head.AddView(reread);
        body.AddView(head);

        LinearLayout Card(string caption)
        {
            var card = Look.Column(this).Pad(16, 12, 16, 12);
            card.Background = new ChamferDrawable(this, Color.ParseColor("#1C2229"), Color.ParseColor("#4B5660"), 0);
            card.AddView(Look.Caption(this, caption, Color.ParseColor("#FF9F39")));
            body.AddView(card.Margins(0, 10, 0, 0));
            return card;
        }
        var bodyCard = Card("Camera body");
        var model = Look.Text(this, Work.CameraName, 22, Look.Bright, heading: true);
        bodyCard.AddView(model.Margins(0, 6, 0, 8));
        var bodyRows = Look.Column(this);
        bodyCard.AddView(bodyRows);
        var clock = Look.Secondary(this, "Set camera clock", 13).Pad(10, 6, 10, 6);
        clock.Click += (_, _) => ConfirmClock();
        bodyCard.AddView(clock.Margins(0, 8, 0, 0));
        var power = Card("Power  /  storage");
        var powerRows = Look.Column(this);
        power.AddView(powerRows.Margins(0, 8, 0, 0));
        page.AddView(Footer(""));

        void Readout(LinearLayout panel, string label, string? value, double? percent = null)
        {
            var line = Look.Row(this).Pad(0, 4, 0, 4);
            line.AddView(Look.Text(this, label, 13, Look.ReadoutLabel), Look.Weight());
            var text = Look.Text(this, string.IsNullOrWhiteSpace(value) ? "Unavailable" : value, 13, Look.Bright);
            text.SetTypeface(Look.Body, TypefaceStyle.Bold);
            line.AddView(text);
            panel.AddView(line);
            if (percent is double p) {
                var meter = new Meter(this, 5) { Value = p, Track = Color.DimGray };
                panel.AddView(meter.Margins(0, 2, 0, 10));
            }
        }
        CameraInfo? drawn = null;
        refresh = () => {
            Look.Enable(reread, !Work.Running);
            var info = Work.Body;
            Look.Enable(clock, !Work.Running && info?.ClockDrift != null);
            summary.Text = info == null ? "" : $"{info.Operations.Length} operations / {info.Properties.Length} properties";
            state.Text = Work.Running ? "Reading camera information…" : Work.BodyMessage ?? (info == null ? "Camera not read yet" : $"Wi-Fi snapshot  /  {DateTime.Now:HH:mm:ss}");
            if (info == null || info == drawn) return;
            drawn = info;
            model.Text = Work.CameraName;
            bodyRows.RemoveAllViews();
            powerRows.RemoveAllViews();
            Readout(bodyRows, "Manufacturer", info.Manufacturer);
            Readout(bodyRows, "Device version", info.Version);
            Readout(bodyRows, "Serial number", info.Serial);
            var shown = info.Clock;
            if (shown?.Length >= 15 && DateTime.TryParseExact(shown[..15], "yyyyMMdd'T'HHmmss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time)) shown = time.ToString("dd MMM yyyy  HH:mm:ss");
            Readout(bodyRows, "Camera clock", shown);
            if (info.ClockDrift is TimeSpan drift) Readout(bodyRows, "UTC clock accuracy", Clock.Drift(drift));
            if (info.ZoneOffset is TimeSpan zone) Readout(bodyRows, "Camera time zone", Clock.Offset(zone));
            Readout(bodyRows, "Wi-Fi address", Store.Host(this));
            Readout(powerRows, "Battery", info.Battery is int level ? $"{level}%" : null, info.Battery);
            if (info.Cards.Count == 0) Readout(powerRows, "Storage", null);
            foreach (var card in info.Cards) {
                Readout(powerRows, "Card", card.Description);
                Readout(powerRows, "Capacity", card.Capacity is ulong max ? $"{max / 1e9:0.#} GB" : null);
                Readout(powerRows, "Free space", card.Free is ulong free ? $"{free / 1e9:0.#} GB" : null);
                if (card.Capacity is ulong total && card.Free is ulong left && left <= total) {
                    double used = 100.0 * (total - left) / total;
                    Readout(powerRows, "Used", $"{used:0.#}%", used);
                }
            }
        };
        return page;
    }

    void ConfirmClock()
    {
        var zone = Work.Body?.ZoneOffset;
        var phone = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        var note = zone is TimeSpan z && Math.Abs((z - phone).TotalMinutes) >= 1
            ? $"\n\nThe camera's time zone is {Clock.Offset(z)} but this phone's is {Clock.Offset(phone)}, so afterwards the camera will show " +
              $"{DateTime.UtcNow + z:HH:mm}. To avoid that, change Time zone or Daylight saving in the camera's Date/Time menu first."
            : "";
        new AlertDialog.Builder(this)
            .SetTitle("Set camera clock")!
            .SetMessage($"Set the {Work.CameraName} clock to this phone's time ({DateTime.Now:dd MMM yyyy HH:mm:ss})?\n\n" +
                "Only the time is changed. The camera's time zone and daylight saving settings stay as they are." + note)!
            .SetPositiveButton("Set clock", async (_, _) => { await Work.SetClock(this); await Work.ReadBody(this); })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .Show();
    }

    // ---------- Settings ----------

    /// <summary>Camera's own Wi-Fi: Beamly asks Android to join and hold it, so Android does not drop it for lacking internet.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    LinearLayout DirectPanel()
    {
        var panel = Look.Column(this).Pad(14, 14, 14, 14);
        panel.Background = new PanelDrawable(this);
        panel.AddView(Look.Caption(this, "Camera Wi-Fi (direct)"));
        EditText Field(string value, string hint, bool secret)
        {
            var field = new EditText(this) { Text = value, Hint = hint };
            field.InputType = secret ? Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextVariationPassword
                                     : Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagNoSuggestions;
            field.SetTextColor(Look.Bright);
            field.SetHintTextColor(Look.Dim);
            field.SetSingleLine();
            // SetSingleLine swaps in its own transformation, which would show the password; mask it again.
            if (!secret) { panel.AddView(field); return field; }
            field.TransformationMethod = Android.Text.Method.PasswordTransformationMethod.Instance;
            // Eye toggle: hidden each time Settings opens; tap to read the password back, tap again to hide it.
            var row = Look.Row(this);
            row.SetGravity(GravityFlags.CenterVertical);
            row.AddView(field, Look.Weight());
            var eye = Look.Text(this, "👁", 24, Look.Fore);
            eye.Gravity = GravityFlags.Center;
            eye.SetMinWidth(this.Dp(48));
            eye.SetMinHeight(this.Dp(48));
            eye.Alpha = 0.5f;
            eye.ContentDescription = "Show password";
            eye.Click += (_, _) => {
                bool hidden = field.TransformationMethod is Android.Text.Method.PasswordTransformationMethod;
                field.TransformationMethod = hidden ? Android.Text.Method.SingleLineTransformationMethod.Instance : Android.Text.Method.PasswordTransformationMethod.Instance;
                field.SetSelection(field.Text?.Length ?? 0);
                eye.Alpha = hidden ? 1f : 0.5f;
                eye.ContentDescription = hidden ? "Hide password" : "Show password";
            };
            row.AddView(eye);
            panel.AddView(row);
            return field;
        }
        var ssid = Field(Store.CameraSsid(this), "Network name, e.g. EOS80D-123_Canon0A", false);
        var password = Field(Store.CameraPassword(this), "Password shown on the camera", true);
        var state = Look.Text(this, "", 12, Look.Muted);
        panel.AddView(state.Margins(0, 4, 0, 8));
        var join = Look.Secondary(this, "", 14);
        join.SetTextColor(Color.ParseColor("#FFAC44"));
        panel.AddView(join, new LinearLayout.LayoutParams(-1, this.Dp(44)));
        join.Click += (_, _) => {
            if (CameraWifi.Requested) { CameraWifi.Disconnect(this); return; }
            var name = ssid.Text?.Trim() ?? "";
            if (name.Length == 0) { state.Text = "Enter the network name the camera shows."; return; }
            Store.SaveCameraWifi(this, name, password.Text ?? "");
            CameraWifi.Connect(this, name, password.Text ?? "");
        };
        void Show()
        {
            join.Text = CameraWifi.Requested ? "Leave camera Wi-Fi" : "Join camera Wi-Fi";
            state.Text = CameraWifi.State.Length > 0 ? CameraWifi.State
                : "For Easy connection: Beamly joins the camera's network and keeps it while you copy. " +
                  "The 80D shows this password only when you edit the connection's settings on the camera.";
        }
        Show();
        directShow = Show;
        return panel;
    }

    Button? discoverButton;
    Action? directShow;
    Android.Net.Network? lastCameraNetwork;

    // One app-wide listener: refresh the screen, and look for the camera as soon as its network comes up.
    void CameraWifiChanged() => RunOnUiThread(() => {
        Refresh();
        var network = CameraWifi.Network;
        bool changed = !Equals(network, lastCameraNetwork);
        if (network != null && changed && screen == Screen.Settings) discoverButton?.PerformClick();
        lastCameraNetwork = network;
        // Joining or losing the camera's Wi-Fi changes whether the camera can answer: check now rather than at the next interval.
        if (changed) ScheduleCheck(network != null ? 1500 : 0);
    });

    View SettingsScreen()
    {
        directShow = null;
        discoverButton = null;
        var scroll = new ScrollView(this);
        var page = Look.Column(this).Pad(14, 14, 14, 14);
        scroll.AddView(page);
        var card = Look.Column(this).Pad(14, 14, 14, 14);
        card.Background = new PanelDrawable(this);
        page.AddView(card);
        card.AddView(Look.Caption(this, "Camera address"));
        var address = new EditText(this) { Text = Store.Host(this), Hint = "192.168.1.68", InputType = Android.Text.InputTypes.ClassText };
        address.SetTextColor(Look.Bright);
        address.SetHintTextColor(Look.Dim);
        address.SetSingleLine();
        card.AddView(address);
        var state = Look.Text(this, "Discover a Canon EOS camera on this network or enter its address.", 12, Look.Muted);
        card.AddView(state.Margins(0, 4, 0, 8));
        var found = Look.Column(this);
        card.AddView(found);
        var buttons = Look.Row(this);
        var discover = Look.Secondary(this, "Discover", 14);
        discoverButton = discover;
        discover.SetTextColor(Color.ParseColor("#FFAC44"));
        buttons.AddView(discover, Look.Weight(1, this.Dp(44)));
        var save = Look.Primary(this, "Save");
        save.TextSize = 15;
        buttons.AddView(save, new LinearLayout.LayoutParams(0, this.Dp(44), 1) { LeftMargin = this.Dp(8) });
        card.AddView(buttons.Margins(0, 8, 0, 0));
        FoundCamera[] results = [];
        discover.Click += async (_, _) => {
            Look.Enable(discover, false);
            state.Text = "Searching…";
            found.RemoveAllViews();
            try {
                results = await Work.Discover(this, true);
                state.Text = results.Length switch {
                    0 => "No EOS camera found. Wake the camera or enter its IP.",
                    1 => $"{results[0].Model} found. Save to use this address.",
                    _ => "Choose a camera, then save."
                };
                foreach (var camera in results) {
                    var pick = Look.Secondary(this, $"{camera.Model}   {camera.Address}", 13);
                    pick.Click += (_, _) => address.Text = camera.Address;
                    found.AddView(pick.Margins(0, 0, 0, 6));
                }
                if (results.Length == 1) address.Text = results[0].Address;
            } catch (Exception ex) {
                state.Text = "Discovery failed. Enter the IP manually. " + ex.Message;
            } finally { Look.Enable(discover, true); }
        };
        save.Click += (_, _) => {
            var ip = address.Text?.Trim() ?? "";
            if (!System.Net.IPAddress.TryParse(ip, out _)) { state.Text = "Enter the camera IP address."; return; }
            var match = results.FirstOrDefault(r => r.Address == ip);
            Store.SaveCamera(this, ip, match?.Id ?? (ip == Store.Host(this) ? Store.CameraId(this) : null));
            if (match != null) Work.CameraName = match.Model.StartsWith("Canon ") ? match.Model[6..] : match.Model;
            Work.Rows = [];
            Thumbs.Reset(null);
            Show(Screen.Main);
        };

        if (CameraWifi.Supported) page.AddView(DirectPanel().Margins(0, 12, 0, 0));

        // How often the dot beside the camera's name is confirmed.
        var watch = Look.Column(this).Pad(14, 14, 14, 14);
        watch.Background = new PanelDrawable(this);
        page.AddView(watch.Margins(0, 12, 0, 0));
        watch.AddView(Look.Caption(this, "Connection check"));
        int[] minutes = [0, 1, 2, 5, 10, 15, 30];
        var labels = minutes.Select(m => m == 0 ? "Only when Beamly opens" : m == 1 ? "Every minute" : $"Every {m} minutes").ToList();
        var interval = new Spinner(this) { Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerDropDownItem, labels) };
        interval.Background = new ChamferDrawable(this, Look.Steel, Color.ParseColor("#6B7682"), 0);
        int chosen = Array.IndexOf(minutes, Store.CheckMinutes(this));
        interval.SetSelection(chosen < 0 ? 2 : chosen);
        interval.ItemSelected += (_, e) => {
            if (minutes[e.Position] == Store.CheckMinutes(this)) return;
            Store.SaveCheckMinutes(this, minutes[e.Position]);
            ScheduleCheck(0);
        };
        watch.AddView(interval.Margins(0, 8, 0, 0));
        interval.LayoutParameters!.Height = this.Dp(40);
        watch.AddView(Look.Text(this, "The dot beside the camera's name turns green while the camera answers and red when it does not. " +
            "Checks are light and skipped while Beamly is already talking to the camera.", 12, Look.Muted).Margins(0, 8, 0, 0));

        var place = Look.Column(this).Pad(14, 14, 14, 14);
        place.Background = new PanelDrawable(this);
        page.AddView(place.Margins(0, 12, 0, 0));
        place.AddView(Look.Caption(this, "Archive destination"));
        var current = Look.Text(this, Store.Archive(this)?.Label ?? "Not chosen", 15, Look.Bright);
        place.AddView(current.Margins(0, 6, 0, 8));
        var choose = Look.Secondary(this, "Change destination", 14);
        choose.Click += (_, _) => ChooseDestination();
        place.AddView(choose, new LinearLayout.LayoutParams(-1, this.Dp(44)));
        place.AddView(Look.Text(this, "The gallery keeps photos in Pictures/Beamly. A chosen folder can be phone storage, an SD card, " +
            "a USB drive or a cloud app that offers a folder. RAW files are stored either way, but some gallery apps do not show them.", 12, Look.Muted).Margins(0, 8, 0, 0));
        refresh = () => { current.Text = Store.Archive(this)?.Label ?? "Not chosen"; directShow?.Invoke(); };
        return scroll;
    }

    sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View view, WindowInsets insets)
        {
#pragma warning disable CA1422
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R) {
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars());
                view.SetPadding(bars.Left, bars.Top, bars.Right, bars.Bottom);
            } else view.SetPadding(insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
            return insets;
        }
    }
}

/// <summary>Clock wording shared with the desktop Camera tab.</summary>
static class Clock
{
    public static string Drift(TimeSpan drift)
    {
        var size = TimeSpan.FromSeconds(Math.Round(Math.Abs(drift.TotalSeconds)));
        if (size.TotalSeconds < 3) return "Accurate (within 3 s)";
        string amount = size.TotalHours >= 1 ? $"{(int)size.TotalHours} h {size.Minutes} min"
            : size.TotalMinutes >= 1 ? $"{size.Minutes} min {size.Seconds} s" : $"{size.Seconds} s";
        return amount + (drift > TimeSpan.Zero ? " fast" : " slow");
    }

    public static string Offset(TimeSpan offset)
    {
        var minutes = (int)Math.Round(offset.TotalMinutes);
        return $"UTC{(minutes < 0 ? "-" : "+")}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}";
    }
}

/// <summary>Aperture logo from the desktop title bar.</summary>
sealed class Aperture(Context context) : View(context)
{
    readonly Paint paint = new(PaintFlags.AntiAlias) { Color = Color.White };
    protected override void OnDraw(Canvas canvas)
    {
        float r = Math.Min(Width, Height) / 2f - 1, cx = Width / 2f, cy = Height / 2f;
        paint.SetStyle(Paint.Style.Fill);
        canvas.DrawCircle(cx, cy, r, paint);
        paint.Color = Look.Bar;
        paint.StrokeWidth = Context!.Dp(1.6);
        for (int i = 0; i < 6; i++) {
            double a = i * Math.PI / 3, b = a + Math.PI / 2.4;
            canvas.DrawLine(cx + (float)(r * .32 * Math.Cos(a)), cy + (float)(r * .32 * Math.Sin(a)),
                cx + (float)(r * Math.Cos(b)), cy + (float)(r * Math.Sin(b)), paint);
        }
        paint.SetStyle(Paint.Style.Fill);
        canvas.DrawCircle(cx, cy, r * .3f, paint);
        paint.Color = Color.White;
    }
}

/// <summary>Amber folder outline beside the archive destination.</summary>
sealed class Folder(Context context) : View(context)
{
    readonly Paint paint = new(PaintFlags.AntiAlias) { Color = Look.Amber };
    protected override void OnDraw(Canvas canvas)
    {
        paint.SetStyle(Paint.Style.Stroke);
        paint.StrokeWidth = Context!.Dp(2);
        paint.StrokeJoin = Paint.Join.Round;
        float w = Width - paint.StrokeWidth, h = Height - paint.StrokeWidth, o = paint.StrokeWidth / 2;
        using var path = new Android.Graphics.Path();
        path.MoveTo(o, o + h * .1f); path.LineTo(o + w * .38f, o + h * .1f); path.LineTo(o + w * .48f, o + h * .28f);
        path.LineTo(o + w, o + h * .28f); path.LineTo(o + w, o + h); path.LineTo(o, o + h); path.Close();
        canvas.DrawPath(path, paint);
    }
}
