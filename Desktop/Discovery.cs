using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media;

namespace Beamly;

public partial class MainWindow
{
    readonly Func<string?,Guid?,CancellationToken,Task<FoundCamera[]>>? discover;
    readonly CancellationTokenSource lifetime = new();
    Task<FoundCamera[]>? pendingSearch;
    FoundCamera[] candidates = [];
    Guid? preferred;
    DateTime verifiedAt;
    string CameraKey => Path.Combine(Settings,"camera-id.txt");

    void SetAddress(string address, Guid? identity)
    {
        Directory.CreateDirectory(Settings);
        File.WriteAllLines(Config,[address,root]);
        if (identity != preferred) File.WriteAllText(CameraKey,identity?.ToString() ?? "");
        if (address != host || (preferred != null && identity != preferred)) {
            background?.Cancel();
            bodyLoaded = clockReadable = SetClock.IsEnabled = false;
            BodyReadings.Children.Clear();
            PowerReadings.Children.Clear();
            BodyModel.Text = address;
            BodyState.Text = "Read camera information over Wi-Fi";
            if (identity == null || identity != preferred) {
                ClearGallery();
                Reset();
                DisplayTab(FilesTab);
            } else if (source == host) source = address;
        }
        host = address;
        preferred = identity;
        verifiedAt = identity == null ? default : DateTime.UtcNow;
        Host.Text = address;
        Link.ToolTip = address;
    }

    Task<FoundCamera[]> Search(bool all = false)
    {
        if (!all && pendingSearch is { IsCompleted:false }) return pendingSearch;
        var address = host;
        var id = all ? null : preferred;
        return pendingSearch = Task.Run(() => discover!(address,id,lifetime.Token));
    }

    FoundCamera? Best(FoundCamera[] results)
    {
        if (preferred.HasValue) return results.FirstOrDefault(x=>x.Id == preferred);
        return results.FirstOrDefault(x=>x.Address == host) ?? (results.Length == 1 ? results[0] : null);
    }

    async void DiscoverOnLaunch(object sender,RoutedEventArgs args)
    {
        Loaded -= DiscoverOnLaunch;
        Link.Text = "Searching for camera…";
        Lamp.Fill = Brushes.Orange;
        try {
            var results = await Search();
            if (running || lifetime.IsCancellationRequested || verifiedAt != default) return;
            if (!Actions.IsEnabled) {
                ShowLink("Standby");
                Lamp.Fill = Brushes.LightSlateGray;
                return;
            }
            if (Best(results) is { } camera) {
                cameraName = ShortName(camera.Model);
                SetAddress(camera.Address,camera.Id);
                Lamp.Fill = Brushes.LightGreen;
                ShowLink("Found");
                StartBackground();
            } else {
                Link.Text = results.Length == 0 ? "Camera not found" : "Choose camera in Settings";
            }
        } catch (Exception ex) {
            if (!running && !lifetime.IsCancellationRequested) {
                Link.Text = "Discovery unavailable";
                Link.ToolTip = ex.Message;
            }
        }
    }

    // Share an in-flight startup search, but leave manual PTP/IP usable on networks
    // that filter multicast or block the camera's description endpoint.
    async Task ResolveAddress(CancellationToken token)
    {
        // Wait for both PTP/IP channels to close before starting a foreground session.
        await backgroundTask;
        token.ThrowIfCancellationRequested();
        if (discover == null || DateTime.UtcNow - verifiedAt < TimeSpan.FromSeconds(15)) return;
        Link.Text = "Searching for camera…";
        FoundCamera[] results;
        try { results = await Search().WaitAsync(token); }
        catch (Exception e) when (e is System.Net.NetworkInformation.NetworkInformationException or System.Net.Sockets.SocketException) {
            results = [];
        }
        token.ThrowIfCancellationRequested();
        if (Best(results) is { } camera) {
            cameraName = ShortName(camera.Model);
            SetAddress(camera.Address,camera.Id);
        }
        else if (results.Length > 0)
            throw new IOException("Select the camera in Settings, then save its address.");
        if (host.Length == 0) throw new IOException("Wake the camera or enter its IP address in Settings.");
        ShowLink("Connecting");
    }

    async void DiscoverClick(object sender,RoutedEventArgs args)
    {
        DiscoverButton.IsEnabled = false;
        DiscoveryState.Text = "Searching…";
        candidates = [];
        Choices.Visibility = Visibility.Collapsed;
        try {
            var results = await Search(all:true);
            if (Preferences.Visibility != Visibility.Visible || lifetime.IsCancellationRequested) return;
            candidates = results;
            var match = Best(results);
            if (results.Length > 1) {
                Choices.ItemsSource = results.Select(c=>c.Address).ToArray();
                Choices.Visibility = Visibility.Visible;
                Choices.SelectedItem = match?.Address;
            } else if (results.Length == 1) match = results[0];
            if (match != null) Host.Text = match.Address;
            DiscoveryState.Text = results.Length switch {
                0 => "No EOS camera found. Wake the camera or enter its IP.",
                1 => $"{ShortName(results[0].Model)} found. Save to use this address.",
                _ => "Select an address and save."
            };
        } catch (Exception ex) {
            DiscoveryState.Text = "Discovery failed. Enter the IP manually.";
            DiscoveryState.ToolTip = ex.Message;
        } finally { DiscoverButton.IsEnabled = true; }
    }

    void ChooseAddress(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Choices.SelectedItem is string ip) Host.Text = ip;
    }
}
