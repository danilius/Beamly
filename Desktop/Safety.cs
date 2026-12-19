using System.Windows;
using System.Windows.Media;

namespace Beamly;

public partial class MainWindow
{
    const string NotSafeFilter = "Not safe to format";
    Result[] notSafe = [];

    async void CheckFormat(object sender, RoutedEventArgs e)
    {
        if (running) return;
        // The check needs a fresh inventory of this camera compared with this archive.
        if (comparedRoot != root || source != host || rows.Length == 0) {
            Status.Text = "Press Info to scan the camera, then check again.";
            return;
        }
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        bool resume = LoadingBackground;
        BeginOperation(cts, true);
        Headline.Text = "Checking archive…";
        Summary.Text = Amount.Text = "";
        var current = rows;
        try {
            var log = Downloads.Read();
            var report = await Task.Run(() => FormatCheck.Run(current, log, token, (done, count) => {
                if (done % 25 == 0 || done == count) Dispatcher.Invoke(() => Status.Text = $"Verifying {done:N0} of {count:N0}");
            }));
            ShowFormatReport(report);
        } catch (Exception ex) {
            Headline.Text = token.IsCancellationRequested ? "Check cancelled" : "Check stopped";
            Status.Text = token.IsCancellationRequested ? "Nothing was changed." : ex.GetBaseException().Message;
        } finally {
            EndOperation();
            if (resume) StartBackground();
        }
    }

    void ShowFormatReport(FormatReport report)
    {
        notSafe = report.NotSafe.Select(r => report.Changed.Contains(r) ? r with { Status = "Changed since download" } : r).ToArray();
        string checks = $"{report.HashVerified:N0} re-verified by SHA-256, {report.SizeOnly:N0} matched by name and size";
        if (report.Safe) {
            Headline.Text = "Safe to format";
            Status.Text = $"All {report.Files:N0} camera files are in the archive.";
            Summary.Text = checks + (report.SizeOnly > 0 ? " (copied before Beamly recorded hashes)" : "");
            Lamp.Fill = Brushes.LightGreen;
            return;
        }
        Headline.Text = report.Files == 0 ? "Nothing to check" : "Not safe to format";
        Status.Text = report.Changed.Length > 0
            ? $"{report.Changed.Length:N0} archive {(report.Changed.Length == 1 ? "copy has" : "copies have")} changed since download. Restore {(report.Changed.Length == 1 ? "it" : "them")} from the card."
            : notSafe.Length == 1 ? Explain(notSafe[0]) : $"{notSafe.Length:N0} camera files are not safely archived.";
        Summary.Text = checks;
        Lamp.Fill = Brushes.Coral;
        if (notSafe.Length == 0) return;
        var labels = ((string[]?)Filter.ItemsSource ?? ["All files"]).Where(l => l != NotSafeFilter).ToList();
        labels.Insert(1, NotSafeFilter);
        Filter.ItemsSource = labels.ToArray();
        Filter.SelectedItem = NotSafeFilter;
    }
}
