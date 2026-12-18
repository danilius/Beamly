using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CardCheck;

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
        BodyState.Text = $"Wi-Fi snapshot   /   {DateTime.Now:HH:mm:ss}    •    {info.Operations.Length} operations    •    {info.Properties.Length} properties";
    }

    async void RefreshBody(object sender, RoutedEventArgs e) => await LoadBody();

    async void OpenBody(object sender, RoutedEventArgs e)
    {
        if (running || !Actions.IsEnabled) return;
        SetExpanded(true);
        DisplayTab(CameraTab);
        await LoadBody();
    }

    async Task LoadBody()
    {
        if (running) return;
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var previous = (Headline.Text,Status.Text,Amount.Text,Busy.Value);
        BeginOperation(cts,true);
        Link.Text = "EOS 80D   /   Connecting";
        Lamp.Fill = Brushes.Orange;
        BodyState.Text = "Reading camera information…";
        BodyReadings.Children.Clear();
        PowerReadings.Children.Clear();
        BodyModel.Text = host;
        try {
            await ResolveAddress(token);
            var info = await Task.Run(() => createCamera(host, Inventory.Identity(Settings)).ReadCameraInfo(token));
            token.ThrowIfCancellationRequested();
            ShowBody(info);
            Link.Text = "EOS 80D   /   Session complete";
            Lamp.Fill = Brushes.LightGreen;
        } catch (Exception ex) {
            verifiedAt = default;
            BodyState.Text = token.IsCancellationRequested ? "Camera check cancelled." :
                ex is OperationCanceledException ? "Connection timed out. Wake the camera and reconnect to Wi-Fi." :
                ex.GetBaseException().Message;
            Lamp.Fill = Brushes.LightSlateGray;
            Link.Text = "EOS 80D   /   Standby";
        } finally {
            EndOperation();
            (Headline.Text,Status.Text,Amount.Text,Busy.Value) = previous;
        }
    }
}
