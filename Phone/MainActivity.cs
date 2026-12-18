using Android.App;
using Result = Android.App.Result;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using CardCheck;
using Uri = Android.Net.Uri;

[assembly: UsesPermission(Android.Manifest.Permission.Internet)]
[assembly: UsesPermission(Android.Manifest.Permission.AccessNetworkState)]
[assembly: UsesPermission(Android.Manifest.Permission.ChangeNetworkState)]

[Activity(Label = "CardCheck", MainLauncher = true, Theme = "@android:style/Theme.Material.Light.NoActionBar",
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize)]
public class MainActivity : Activity
{
    Uri? folder;
    TextView status = null!;
    Button choose = null!;
    Button scan = null!;
    EditText address = null!;
    ListView results = null!;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        var panel = new LinearLayout(this) { Orientation = Orientation.Vertical };
        int pad = (int)(20 * Resources!.DisplayMetrics!.Density);
        panel.SetPadding(pad, pad, pad, pad);
        panel.AddView(new TextView(this) { Text = "CardCheck", TextSize = 28 });
        panel.AddView(new TextView(this) { Text = "Canon EOS 80D  /  Wi-Fi inventory", TextSize = 16 });
        address = new(this) { Hint = "Camera IP address", Text = GetPreferences(FileCreationMode.Private)!.GetString("host", "") };
        address.SetSingleLine();
        panel.AddView(address);
        choose = new(this) { Text = "Choose archive folder (optional)" };
        choose.Click += (_, _) => StartActivityForResult(new Intent(Intent.ActionOpenDocumentTree)
            .AddFlags(ActivityFlags.GrantReadUriPermission), 1);
        panel.AddView(choose);
        scan = new(this) { Text = "List camera files" };
        scan.Click += async (_, _) => await Scan();
        panel.AddView(scan);
        status = new(this) { Text = "Join your home Wi-Fi or camera hotspot first. Select Connect to smartphone on the camera." };
        panel.AddView(status);
        results = new(this);
        panel.AddView(results, new LinearLayout.LayoutParams(-1, 0, 1));
        SetContentView(panel);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != 1 || resultCode != Result.Ok || data?.Data == null) return;
        folder = data.Data;
        choose.Text = DocumentsContract.GetTreeDocumentId(folder);
        scan.Text = "Scan and compare";
    }

    IEnumerable<Entry> Archive(Uri tree)
    {
        const string name = "_display_name", size = "_size";
        var pending = new Stack<(string id, string path)>();
        pending.Push((DocumentsContract.GetTreeDocumentId(tree)!, ""));
        var seen = new HashSet<string>();
        while (pending.TryPop(out var dir)) {
            if (!seen.Add(dir.id)) continue;
            var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, dir.id)!;
            using var c = ContentResolver!.Query(children, ["document_id", name, size, "mime_type"], null, null, null)
                ?? throw new IOException("Cannot read archive.");
            if (c.Extras?.GetBoolean("loading") == true) throw new IOException("Folder still loading. Try again.");
            while (c.MoveToNext()) {
                var filename = c.GetString(1)!;
                var path = dir.path + filename;
                if (c.GetString(3) == "vnd.android.document/directory") pending.Push((c.GetString(0)!, path + "/"));
                else yield return new(filename, c.IsNull(2) ? null : c.GetLong(2), path);
            }
        }
    }

    async Task Scan()
    {
        var host = address.Text!.Trim();
        if (!System.Net.IPAddress.TryParse(host, out _)) { status.Text = "Enter the camera IP address."; return; }
        GetPreferences(FileCreationMode.Private)!.Edit()!.PutString("host", host)!.Apply();
        scan.Enabled = choose.Enabled = address.Enabled = false;
        results.Adapter = null;
        var manager = (ConnectivityManager)GetSystemService(ConnectivityService)!;
        try {
#pragma warning disable CA1422
            var wifi = manager.GetAllNetworks().FirstOrDefault(n =>
                manager.GetNetworkCapabilities(n)?.HasTransport(TransportType.Wifi) == true);
#pragma warning restore CA1422
            if (wifi == null || !manager.BindProcessToNetwork(wifi)) throw new IOException("Join Wi-Fi first.");
            var rows = await Task.Run(() => {
                var camera = new Camera(host, Inventory.Identity(FilesDir!.AbsolutePath));
                var files = camera.Scan(msg => RunOnUiThread(() => status.Text = msg));
                RunOnUiThread(() => status.Text = "Checking files…");
                return Inventory.Compare(files, folder == null ? null : Archive(folder));
            });
            status.Text = Inventory.Summary(rows);
            results.Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleListItem1,
                rows.Select(r => $"{r.File.Name}   {r.Status}\n{r.File.Size:N0} bytes   {r.Location}").ToArray());
        } catch (Exception e) { status.Text = "Scan failed. " + e.Message; }
        finally {
            manager.BindProcessToNetwork(null);
            scan.Enabled = choose.Enabled = address.Enabled = true;
        }
    }
}
 

