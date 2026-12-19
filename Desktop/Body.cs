using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Beamly;

public partial class MainWindow
{
    static string Reading(string? value) => string.IsNullOrWhiteSpace(value) ? "Unavailable" : value;
    static void Readout(Panel panel,string label,string? value,double? percent = null, bool selectable = false)
    {
        var line = new DockPanel { Margin = new Thickness(0,4,0,4) };
        line.Children.Add(new TextBlock { Text = label, Foreground = Brushes.LightSteelBlue });
        if (selectable && !string.IsNullOrWhiteSpace(value)) {
            var field = new TextBox {
                Text = value, IsReadOnly = true, TextAlignment = TextAlignment.Right,
                FontWeight = FontWeights.SemiBold, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Padding = new Thickness(0),
                ToolTip = "Select text and press Ctrl+C to copy"
            };
            System.Windows.Automation.AutomationProperties.SetName(field, label);
            line.Children.Add(field);
        } else {
            line.Children.Add(new TextBlock { Text = Reading(value), HorizontalAlignment = HorizontalAlignment.Right,
                FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = value });
        }
        panel.Children.Add(line);
        if (percent.HasValue) panel.Children.Add(new ProgressBar {
            Height = 5, Margin = new Thickness(0,2,0,12), Foreground = Brushes.DarkOrange,
            Background = Brushes.DimGray, Value = percent.Value, BorderThickness = new Thickness(0)
        });
    }

    void ShowBody(CameraInfo info)
    {
        bodyLoaded = true;
        BodyModel.Text = Reading(info.Model);
        BodyReadings.Children.Clear();
        PowerReadings.Children.Clear();
        Readout(BodyReadings,"Manufacturer",info.Manufacturer);
        Readout(BodyReadings,"Device version",info.Version);
        Readout(BodyReadings,"Serial number",info.Serial,selectable:true);
        var clock = info.Clock;
        if (clock?.Length >= 15 && DateTime.TryParseExact(clock[..15],"yyyyMMdd'T'HHmmss",
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)) clock = time.ToString("dd MMM yyyy   HH:mm:ss");
        Readout(BodyReadings,"Camera clock",clock);
        if (info.ClockDrift is TimeSpan drift) Readout(BodyReadings,"UTC clock accuracy",Drift(drift));
        cameraZone = info.ZoneOffset;
        var pcZone = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        if (info.ZoneOffset is TimeSpan zone)
            Readout(BodyReadings,"Camera time zone",Math.Abs((zone-pcZone).TotalMinutes) < 1 ? $"{Offset(zone)}, same as this PC"
                : $"{Offset(zone)}, this PC {Offset(pcZone)}");
        SetClock.IsEnabled = clockReadable = info.ClockDrift != null;
        Readout(BodyReadings,"Wi-Fi address",host);
        Readout(PowerReadings,"Battery",info.Battery is int level ? $"{level}%" : null,info.Battery);
        if (info.Cards.Count == 0) Readout(PowerReadings,"Storage",null);
        foreach (var card in info.Cards) {
            Readout(PowerReadings,"Card",card.Description);
            Readout(PowerReadings,"Capacity",card.Capacity is ulong max ? Size(max) : null);
            Readout(PowerReadings,"Free space",card.Free is ulong free ? Size(free) : null);
            if (card.Capacity is ulong total && card.Free is ulong left && left <= total) {
                double used = 100.0 * (total-left) / total;
                Readout(PowerReadings,"Used",$"{used:0.#}%",used);
            }
        }
        cameraName = ShortName(info.Model);
        BodyState.Text = info.ZoneOffset is TimeSpan z && Math.Abs((z-pcZone).TotalMinutes) >= 1
            ? "Camera time zone differs from this PC. Check Time zone and Daylight saving in the camera's Date/Time menu."
            : $"Wi-Fi snapshot   /   {DateTime.Now:HH:mm:ss}    •    {info.Operations.Length} operations    •    {info.Properties.Length} properties";
    }

    // Rounded to whole seconds; the camera reports whole seconds and Wi-Fi adds a little latency.
    static string Drift(TimeSpan drift)
    {
        var size = TimeSpan.FromSeconds(Math.Round(Math.Abs(drift.TotalSeconds)));
        if (size.TotalSeconds < 3) return "Accurate (within 3 s)";
        string amount = size.TotalHours >= 1 ? $"{(int)size.TotalHours} h {size.Minutes} min"
            : size.TotalMinutes >= 1 ? $"{size.Minutes} min {size.Seconds} s" : $"{size.Seconds} s";
        return amount + (drift > TimeSpan.Zero ? " fast" : " slow");
    }

    static string Offset(TimeSpan offset)
    {
        var minutes = (int)Math.Round(offset.TotalMinutes);
        return $"UTC{(minutes < 0 ? "-" : "+")}{Math.Abs(minutes)/60:00}:{Math.Abs(minutes)%60:00}";
    }

    TimeSpan? cameraZone;

    async void SetClockClick(object sender, RoutedEventArgs e)
    {
        if (running) return;
        var pcZone = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        // The camera shows UTC plus its own zone, so a zone mismatch changes the displayed time too.
        string zoneNote = cameraZone is TimeSpan zone && Math.Abs((zone-pcZone).TotalMinutes) >= 1
            ? $"\n\nThe camera's time zone is {Offset(zone)} but this PC's is {Offset(pcZone)}, so afterwards the camera will show " +
              $"{DateTime.UtcNow + zone:HH:mm}. To avoid that, change Time zone or Daylight saving in the camera's Date/Time menu first."
            : "";
        var answer = MessageBox.Show(this,
            $"Set the {cameraName} clock to this PC's time ({DateTime.Now:dd MMM yyyy HH:mm:ss})?\n\n" +
            "Only the time is changed. The camera's time zone and daylight saving settings stay as they are." + zoneNote,
            "Set camera clock", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        BeginOperation(cts,true);
        ShowLink("Setting clock");
        Lamp.Fill = Brushes.Orange;
        BodyState.Text = "Setting the camera clock…";
        string? failure = null;
        try {
            await ResolveAddress(token);
            var after = await Task.Run(() => createCamera(host, Inventory.Identity(Settings)).SetClock(token));
            if (after == null) failure = "Clock set, but the camera did not report the new time. Refresh to check.";
        } catch (Exception ex) {
            failure = token.IsCancellationRequested ? "Clock change cancelled." : ex.GetBaseException().Message;
        } finally { EndOperation(); }
        await LoadBody();
        if (failure != null) BodyState.Text = failure;
    }

    async void RefreshBody(object sender, RoutedEventArgs e) => await LoadBody();

    async void OpenBody(object sender, RoutedEventArgs e)
    {
        if (running || !Actions.IsEnabled) return;
        SetExpanded(true);
        DisplayTab(CameraTab);
        await EnsureBody();
    }

    Task EnsureBody() => bodyLoaded || LoadingBackground ? Task.CompletedTask : LoadBody();

    async Task LoadBody()
    {
        if (running) return;
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var previous = (Headline.Text,Status.Text,Amount.Text,Busy.Value);
        BeginOperation(cts,true);
        ShowLink("Connecting");
        Lamp.Fill = Brushes.Orange;
        BodyState.Text = "Reading camera information…";
        BodyReadings.Children.Clear();
        PowerReadings.Children.Clear();
        bodyLoaded = clockReadable = false;
        BodyModel.Text = host;
        try {
            await ResolveAddress(token);
            var info = await Task.Run(() => createCamera(host, Inventory.Identity(Settings)).ReadCameraInfo(token));
            token.ThrowIfCancellationRequested();
            ShowBody(info);
            ShowLink("Session complete");
            Lamp.Fill = Brushes.LightGreen;
        } catch (Exception ex) {
            verifiedAt = default;
            BodyState.Text = token.IsCancellationRequested ? "Camera check cancelled." :
                ex is OperationCanceledException ? "Connection timed out. Wake the camera and reconnect to Wi-Fi." :
                ex.GetBaseException().Message;
            Lamp.Fill = Brushes.LightSlateGray;
            ShowLink("Standby");
        } finally {
            EndOperation();
            if (bodyLoaded) StartBackground();
            (Headline.Text,Status.Text,Amount.Text,Busy.Value) = previous;
        }
    }
}
