using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CardCheck;

public partial class MainWindow
{
    const int PageSize = 12;
    int pageIndex;
    List<Entry>? galleryEntries;
    readonly Dictionary<Entry, BitmapSource?> previews = [];
    readonly HashSet<Entry> chosen = [];

    void ClearGallery()
    {
        galleryEntries = null;
        pageIndex = 0;
        previews.Clear();
        chosen.Clear();
        Tiles.Children.Clear();
        UpdateTools();
    }

    void UpdateTools()
    {
        int count = ((galleryEntries?.Count ?? 0) + PageSize - 1) / PageSize;
        Previous.IsEnabled = pageIndex > 0;
        Next.IsEnabled = pageIndex + 1 < count;
        PageNumber.Text = count == 0 ? "—" : $"{pageIndex + 1} / {count}";
        SaveTiles.IsEnabled = chosen.Count != 0;
        SaveTiles.Content = $"Download selected ({chosen.Count})";
    }

    async void RefreshGallery(object sender, RoutedEventArgs e)
    {
        ClearGallery();
        await LoadPage(0);
    }

    async void TurnPage(object sender, RoutedEventArgs e) =>
        await LoadPage(pageIndex + (sender == Next ? 1 : -1));

    void ClearSelection(object sender, RoutedEventArgs e)
    {
        chosen.Clear();
        foreach (CheckBox box in Tiles.Children) box.IsChecked = false;
        UpdateTools();
    }

    static BitmapSource? Decode(byte[]? bytes)
    {
        if (bytes == null || bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8) return null;
        try {
            using var source = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = source;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 160;
            image.EndInit();
            image.Freeze();
            return image;
        } catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException) {
            return null;
        }
    }

    void RenderPage(int page)
    {
        pageIndex = page;
        Tiles.Children.Clear();
        Gallery.ScrollToTop();
        foreach (var item in galleryEntries!.Skip(page * PageSize).Take(PageSize)) {
            var tile = new CheckBox {
                Style = (Style)FindResource("Armour"),
                Content = item.Name, Tag = previews[item], IsChecked = chosen.Contains(item),
                ToolTip = $"{item.Name}   •   {item.DateFolder}   •   {item.Size:N0} bytes"
            };
            tile.Click += (_,_) => {
                if (tile.IsChecked == true) chosen.Add(item);
                else chosen.Remove(item);
                UpdateTools();
            };
            Tiles.Children.Add(tile);
        }
        UpdateTools();
    }

    async Task LoadPage(int page)
    {
        if (running || page < 0) return;
        if (galleryEntries != null && galleryEntries.Skip(page * PageSize).Take(PageSize).All(previews.ContainsKey)) {
            RenderPage(page);
            return;
        }
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        BeginOperation(cts, true);
        Headline.Text = "Loading thumbnails…";
        Amount.Text = "";
        Status.Text = "Connecting to camera…";
        Link.Text = "EOS 80D   /   Connecting";
        Lamp.Fill = Brushes.Orange;
        try {
            await ResolveAddress(token);
            int loaded = 0;
            var images = new Dictionary<Entry, BitmapSource?>();
            var inventory = await Task.Run(() => {
                var camera = createCamera(host, Inventory.Identity(Settings));
                return camera.Thumbnails(galleryEntries, page, PageSize, (entry, bytes) => {
                    token.ThrowIfCancellationRequested();
                    images[entry] = Decode(bytes);
                    Dispatcher.Invoke(() => {
                        if (!token.IsCancellationRequested) Status.Text = $"Preview {++loaded}   /   {entry.Name}";
                    });
                }, token, message => Dispatcher.Invoke(() => {
                    if (!token.IsCancellationRequested) Status.Text = message;
                }));
            });
            token.ThrowIfCancellationRequested();
            galleryEntries = inventory;
            foreach (var pair in images) previews[pair.Key] = pair.Value;
            RenderPage(page);
            Headline.Text = $"{inventory.Count:N0} files on camera";
            Status.Text = images.Values.Any(x => x == null) ? "Some previews unavailable. You can still select those files." :
                "Tick images across pages, then choose Download selected.";
            Link.Text = "EOS 80D   /   Session complete";
            Lamp.Fill = Brushes.LightGreen;
        } catch (Exception ex) {
            verifiedAt = default;
            Headline.Text = token.IsCancellationRequested ? "Cancelled" : "Preview unavailable";
            Status.Text = token.IsCancellationRequested ? "Preview loading stopped. No photos saved." : ex.GetBaseException().Message;
            Link.Text = "EOS 80D   /   Standby";
            Lamp.Fill = Brushes.LightSlateGray;
            UpdateTools();
        } finally { EndOperation(); }
    }
}

