using Beamly;
using System.Net;
using System.Net.Sockets;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;

class SmokeTest
{
    [STAThread]
    static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window = new MainWindow();
        void Preview(string name)
        {
            var element = (FrameworkElement)window.Content;
            element.Measure(new Size(950, double.PositiveInfinity));
            element.Arrange(new Rect(0, 0, 950, element.DesiredSize.Height));
            window.UpdateLayout();
            if (args.Length < 3) return;
            var bmp = new RenderTargetBitmap(950,(int)element.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(args[2],name+".png"));
            encoder.Save(stream);
        }
        void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Preview("launch");
        Click("ChangePath");
        Preview("edit");
        if (((TextBox)window.FindName("Archive")).Visibility != Visibility.Visible) throw new Exception("Editor failed");
        var files = Reports.ReadReport(args[0]);
        var rows = Inventory.Compare(files, Inventory.Local(args[1]));
        window.Close();
        window = new MainWindow();
        window.ShowRows(args[1], "offline", rows);
        Click("DetailsButton");
        Preview("info");
        window.Measure(new Size(1120, 750));
        window.Arrange(new Rect(0, 0, 1120, 750));
        window.UpdateLayout();
        var filter = (ComboBox)window.FindName("Filter");
        var table = (DataGrid)window.FindName("Table");
        if (rows.Any(x=>x.NeedsReview)) {
            Click("ReviewButton");
            if (table.Items.Count != rows.Count(x=>x.NeedsReview)) throw new Exception("Review filter failed");
            Click("ReviewButton");
        }
        if (table.Items.Count != rows.Length) throw new Exception("Wrong row count");
        foreach (var group in rows.GroupBy(x => x.Status)) {
            filter.SelectedItem = group.Key;
            if (table.Items.Count != group.Count()) throw new Exception("Incorrect filter");
            Console.WriteLine($"{group.Key} {table.Items.Count}");
        }
        window.Close();

        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var temp = Directory.CreateTempSubdirectory();
        try {
            void WaitUntil(Func<bool> done)
            {
                var deadline = DateTime.UtcNow.AddSeconds(4);
                while (!done() && DateTime.UtcNow < deadline) {
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(()=>{}));
                    Thread.Sleep(5);
                }
                if (!done()) throw new Exception("Discovery timed out");
            }
            var known = Guid.NewGuid();
            var config = Path.Combine(temp.FullName,"desktop.txt");
            File.WriteAllLines(config,["192.168.1.68",temp.FullName]);
            File.WriteAllText(Path.Combine(temp.FullName,"camera-id.txt"),known.ToString());
            var id = Inventory.Identity(temp.FullName);
            var simulator = new CameraSimulator(listener,id);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1,1,96,96,
                System.Windows.Media.PixelFormats.Gray8,null,new byte[] { 127 },1)));
            using var image = new MemoryStream();
            encoder.Save(image);
            using var pageTwo = new ManualResetEventSlim();
            using var releaseFirst = new ManualResetEventSlim();
            using var releaseRest = new ManualResetEventSlim();
            var initial = simulator.Simulate(cameraInfo:true,thumbnail:image.ToArray(),beforePreview:handle => {
                if (handle == 5) {
                    pageTwo.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(8));
                }
                if (handle == 4) releaseRest.Wait(TimeSpan.FromSeconds(8));
            });
            int sessions = 0;
            window = new MainWindow(temp.FullName, (address,guid) => {
                Interlocked.Increment(ref sessions);
                if (address != "192.168.1.70" && address != "192.168.1.72") throw new Exception("Wrong camera");
                return new Camera("127.0.0.1",guid,((IPEndPoint)listener.LocalEndpoint).Port);
            },
                (_,_,_) => Task.FromResult<FoundCamera[]>([
                    new("192.168.1.68",Guid.NewGuid(),"Canon EOS 80D","M-SEARCH"),
                    new("192.168.1.70",known,"Canon EOS 80D","Announcement")
                ]));
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            WaitUntil(()=>File.ReadAllLines(config)[0]=="192.168.1.70");
            WaitUntil(()=>pageTwo.IsSet);
            Click("BodyShortcut");
            var cachedTab = (RadioButton)window.FindName("ThumbTab");
            cachedTab.IsChecked = true;
            cachedTab.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            var cached = (Panel)window.FindName("Tiles");
            if (sessions != 1 || ((TextBlock)window.FindName("BodyModel")).Text != "EOS 80D" ||
                cached.Children.Count != 12 || ((CheckBox)cached.Children[0]).Tag is not BitmapSource ||
                !((Button)window.FindName("DownloadButton")).IsEnabled) throw new Exception("Automatic previews missing");
            Click("Next");
            if (cached.Children.Count != 3 || (string)((CheckBox)cached.Children[0]).Content != "IMG_0005.JPG")
                throw new Exception("Next must immediately display the second page while previews are pending");
            var firstOnPage = (CheckBox)cached.Children[0];
            firstOnPage.ApplyTemplate();
            var displayed = (Image)firstOnPage.Template.FindName("PreviewImage",firstOnPage);
            releaseFirst.Set();
            WaitUntil(()=>displayed.Source is BitmapSource);
            releaseRest.Set();
            WaitUntil(()=>initial.IsCompleted && ((TextBlock)window.FindName("Link")).Text.Contains("Session complete"));
            initial.GetAwaiter().GetResult();
            if (cached.Children[0] != firstOnPage || ((CheckBox)cached.Children[2]).Tag is not BitmapSource)
                throw new Exception("Page two did not finish loading in place");
            Console.WriteLine("Passed single-click Next with delayed and unsupported previews.");
            Click("DetailsButton");
            Click("SettingsButton");
            Click("DiscoverButton");
            WaitUntil(()=>((Button)window.FindName("DiscoverButton")).IsEnabled);
            if (((ComboBox)window.FindName("Choices")).Items.Count != 2) throw new Exception("Expected two cameras");
            Preview("discovery");
            ((TextBox)window.FindName("Host")).Text = "192.168.1.72";
            using var paused = new ManualResetEventSlim();
            var pending = simulator.Simulate(cameraInfo:true,pauseScan:paused.Set);
            Click("SaveAddress");
            WaitUntil(()=>paused.IsSet);
            if (!((Button)window.FindName("InfoButton")).IsEnabled || cached.Children.Count != 0)
                throw new Exception("Switching cameras should clear previews and leave Info available");
            async Task Resume()
            {
                await pending;
                await simulator.Simulate();
                await simulator.Simulate(thumbnail:image.ToArray());
            }
            var resumed = Resume();
            Click("InfoButton");
            WaitUntil(()=>resumed.IsCompleted && cached.Children.Count == 3);
            resumed.GetAwaiter().GetResult();
            Console.WriteLine("Passed automatic camera info, preview cache, Info interruption and preview resume.");
            if (File.ReadAllLines(config)[0] != "192.168.1.72") throw new Exception("Manual IP not saved");
            window.Close();
            Console.WriteLine("Passed automatic IP change, multiple cameras and manual override.");

            var archive = temp.CreateSubdirectory("archive").FullName;
            byte[] payload = new byte[2000000];
            File.WriteAllBytes(Path.Combine(archive,"MVI_0002.MOV"),new byte[100]);
            window = new MainWindow(temp.FullName, (_,guid) => new Camera("127.0.0.1",guid,((IPEndPoint)listener.LocalEndpoint).Port));
            Click("ChangePath");
            ((TextBox)window.FindName("Archive")).Text = archive;
            Click("AcceptPath");
            if (File.ReadAllLines(Path.Combine(temp.FullName,"desktop.txt"))[1] != archive) throw new Exception("Path not saved");
            void Run(string button, Task simulated, string headline, ManualResetEventSlim? cancel = null)
            {
                if (button == "ThumbTab") {
                    var tab = (RadioButton)window.FindName(button);
                    tab.IsChecked = true;
                    tab.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
                } else Click(button);
                var timeout = DateTime.UtcNow.AddSeconds(15);
                while (!((Button)window.FindName("DownloadButton")).IsEnabled && DateTime.UtcNow < timeout) {
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(()=>{}));
                    if (cancel?.IsSet == true) {
                        var stop = (Button)window.FindName("CancelButton");
                        if (stop.Visibility != Visibility.Visible || !stop.IsEnabled) throw new Exception("Cancel not available.");
                        if (button == "DownloadButton" && ((DataGrid)window.FindName("History")).Items.Count != 1)
                            throw new Exception("History did not update during transfer");
                        Click("CancelButton");
                        cancel = null;
                    }
                    Thread.Sleep(2);
                }
                simulated.Wait(TimeSpan.FromSeconds(2));
                if (!simulated.IsCompletedSuccessfully || ((TextBlock)window.FindName("Headline")).Text != headline)
                    throw new Exception(button + " failed: " + ((TextBlock)window.FindName("Status")).Text);
            }
            Run("BodyShortcut",simulator.Simulate(cameraInfo:true),"Ready to scan");
            var serial = ((StackPanel)window.FindName("BodyReadings")).Children.OfType<DockPanel>()
                .SelectMany(row => row.Children.OfType<TextBox>()).Single();
            serial.SelectAll();
            if (!serial.IsReadOnly || serial.SelectedText != "TEST")
                throw new Exception("Serial number must be selectable and read-only.");
            Preview("camera-test");
            if (((TextBlock)window.FindName("BodyModel")).Text != "EOS 80D" ||
                ((StackPanel)window.FindName("PowerReadings")).Children.Count != 7)
                throw new Exception("Camera information missing");
            Console.WriteLine("Passed camera information test without scanning images.");
            Run("RefreshCamera",simulator.Simulate(eosInfo:true),"Ready to scan");
            Preview("camera-full");
            var cameraPanel = (DockPanel)window.FindName("CameraPanel");
            var readings = (StackPanel)window.FindName("BodyReadings");
            var last = (DockPanel)readings.Children[readings.Children.Count - 1];
            var bottom = last.TranslatePoint(new Point(0,last.ActualHeight),cameraPanel).Y;
            if (readings.Children.Count != 7 || last.ActualHeight <= 0 || bottom > cameraPanel.ActualHeight)
                throw new Exception("Full camera readings must fit without scrolling.");
            using var pauseScan = new ManualResetEventSlim();
            Run("InfoButton", simulator.Simulate(pauseScan:pauseScan.Set), "Cancelled",pauseScan);
            Click("DetailsButton");
            Run("DetailsButton", simulator.Simulate(), "2 files to copy");
            if (((DataGrid)window.FindName("Table")).Items.Count != 3) throw new Exception("Details did not auto-scan");
            Click("DetailsButton");
            Run("InfoButton", simulator.Simulate(), "2 files to copy");
            if (((DockPanel)window.FindName("Details")).Visibility != Visibility.Visible) throw new Exception("Info failed to expand");
            if (Directory.GetFiles(archive,"*",SearchOption.AllDirectories).Length != 1) throw new Exception("Info wrote files");
            BatteryCheck? asked = null;
            window.ConfirmLowBattery = check => { asked = check; return false; };
            Run("DownloadButton", simulator.Simulate(payload,batch:true,battery:10,declined:true), "Download not started");
            if (asked is not { Level: 10, Files: 2 } || Directory.GetFiles(archive,"*",SearchOption.AllDirectories).Length != 1)
                throw new Exception("Low battery prompt did not stop the download");
            window.ConfirmLowBattery = _ => throw new Exception("Prompted with a charged battery");
            Console.WriteLine("Passed low-battery prompt before copying.");
            using var pauseTransfer = new ManualResetEventSlim();
            Run("DownloadButton", simulator.Simulate(payload,batch:true,pauseTransfer:pauseTransfer.Set,battery:80), "Cancelled",pauseTransfer);
            if (!((TextBlock)window.FindName("Status")).Text.StartsWith("1 of 2 files saved") ||
                Directory.GetFiles(archive,"*.part",SearchOption.AllDirectories).Length > 0 ||
                !File.ReadAllBytes(Path.Combine(archive,"02_12_2026","IMG_0001.CR2")).SequenceEqual(payload))
                throw new Exception("Failed to preserve completed files or remove partial transfer");
            Run("DownloadButton", simulator.Simulate(payload,batch:true,retry:true,battery:80), "1 file saved");
            if (((DataGrid)window.FindName("History")).Items.Count != 2) throw new Exception("Download history wrong after retry");
            Console.WriteLine("Passed Details auto-scan, Info expand and live download history.");
            Console.WriteLine("Passed cancellation during stalled scan, partial second file and retry.");
            if (Directory.GetFiles(archive,"*",SearchOption.AllDirectories).Length != 3) throw new Exception("Incorrect file count");
            Run("SafeCheck", Task.CompletedTask, "Safe to format");
            if (!((TextBlock)window.FindName("Summary")).Text.StartsWith("2 re-verified by SHA-256, 1 matched by name and size"))
                throw new Exception("Safe check summary wrong: " + ((TextBlock)window.FindName("Summary")).Text);
            var archived = Path.Combine(archive,"02_12_2026","IMG_0001.CR2");
            var original = File.ReadAllBytes(archived);
            var damaged = (byte[])original.Clone();
            damaged[^1] ^= 1;
            File.WriteAllBytes(archived,damaged);
            Run("SafeCheck", Task.CompletedTask, "Not safe to format");
            var flagged = ((DataGrid)window.FindName("Table")).Items.Cast<Result>().ToArray();
            if (flagged is not [{ Status: "Changed since download" }] || flagged[0].File.Name != "IMG_0001.CR2")
                throw new Exception("Changed archive copy not flagged");
            File.WriteAllBytes(archived,original);
            Console.WriteLine("Passed safe-to-format check and detection of a changed archive copy.");
            if (File.Exists("ref/IMG_1100.CR2")) {
                var bytes = File.ReadAllBytes("ref/IMG_1100.CR2");
                var ifd = 16;
                ifd = BitConverter.ToInt32(bytes,ifd+2+12*BitConverter.ToUInt16(bytes,ifd));
                var tags = Enumerable.Range(0,BitConverter.ToUInt16(bytes,ifd)).Select(i=>ifd+2+12*i)
                    .ToDictionary(offset=>BitConverter.ToUInt16(bytes,offset),offset=>BitConverter.ToInt32(bytes,offset+8));
                var jpeg = bytes.AsSpan(tags[513],tags[514]).ToArray();
                Preview("history");
                Run("ThumbTab",simulator.Simulate(payload,thumbnail:jpeg),"3 files on camera");

                var tiles = (System.Windows.Controls.Primitives.UniformGrid)window.FindName("Tiles");
                if (tiles.Children.Count != 3 || !((TextBlock)window.FindName("Status")).Text.Contains("Some previews")) throw new Exception("Incorrect thumbnails");
                var tile = (CheckBox)tiles.Children[0];
                tile.IsChecked = true;
                tile.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Preview("gallery");
                if (!((Button)window.FindName("SaveTiles")).IsEnabled) throw new Exception("Thumbnail selection failed");
                Console.WriteLine("Passed thumbnail loading, unsupported thumbnail fallback and selection.");
            }
            Console.WriteLine("Passed archive editor, Info and one-click Download with simulated camera.");
            window.Close();
        } finally { temp.Delete(true); }
    }
}


