using System.Windows.Media;

namespace Beamly;

public partial class MainWindow
{
    CancellationTokenSource? background;
    Task backgroundTask = Task.CompletedTask;
    bool bodyLoaded;
    bool LoadingBackground => background is { IsCancellationRequested:false };

    void StartBackground()
    {
        if (discover == null || running || closeWhenIdle || lifetime.IsCancellationRequested || LoadingBackground) return;
        if (bodyLoaded && galleryEntries != null && galleryEntries.All(previews.ContainsKey)) return;
        background = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        backgroundTask = LoadBackground(backgroundTask, background);
    }

    async Task LoadBackground(Task previous, CancellationTokenSource source)
    {
        var token = source.Token;
        try {
            await previous;
            token.ThrowIfCancellationRequested();
            var address = host;
            var inventory = galleryEntries;
            bool readBody = !bodyLoaded;
            if (readBody) BodyState.Text = "Reading camera information…";
            ShowLink(readBody ? "Reading camera" : "Loading previews");
            UpdateTools();

            // Keep the cache and page choice on the dispatcher. Only the network
            // and JPEG decoding run on the worker, in one camera session.
            int cursor = 0;
            Entry? NextPreview()
            {
                var entries = galleryEntries!;
                int start = pageIndex * PageSize;
                for (int i = start; i < Math.Min(start + PageSize, entries.Count); i++)
                    if (!previews.ContainsKey(entries[i])) return entries[i];
                while (cursor < entries.Count && previews.ContainsKey(entries[cursor])) cursor++;
                return cursor < entries.Count ? entries[cursor] : null;
            }

            void Update(Action action) => Dispatcher.Invoke(() => {
                token.ThrowIfCancellationRequested();
                action();
            });
            await Task.Run(() => {
                var camera = createCamera(address, Inventory.Identity(Settings));
                camera.ThumbnailFeed(inventory, entries => Update(() => {
                    galleryEntries = entries;
                    if (visibleTiles.Count == 0 || !PageReady(pageIndex)) RenderPage(pageIndex);
                    ShowLink($"Previews {previews.Count:N0} / {entries.Count:N0}");
                }), () => Dispatcher.Invoke(() => {
                    token.ThrowIfCancellationRequested();
                    return NextPreview();
                }), (entry, bytes) => {
                    var image = Decode(bytes);
                    Update(() => {
                        CachePreview(entry,image);
                        ShowLink($"Previews {previews.Count:N0} / {galleryEntries!.Count:N0}");
                    });
                }, token, body: readBody ? info => Update(() => {
                    ShowBody(info);
                    ShowLink("Loading previews");
                    Lamp.Fill = Brushes.LightGreen;
                }) : null);
            }, token);
            token.ThrowIfCancellationRequested();
            ShowLink("Session complete");
            Link.ToolTip = address;
        } catch (Exception ex) {
            if (token.IsCancellationRequested) return;
            PausePreviews();
            verifiedAt = default;
            Link.ToolTip = ex.GetBaseException().Message;
            ShowLink(bodyLoaded ? "Previews paused" : "Check connection");
            Lamp.Fill = Brushes.Orange;
            if (!bodyLoaded) BodyState.Text = ex.GetBaseException().Message;
        } finally {
            if (background == source) background = null;
            source.Dispose();
        }
    }
}
