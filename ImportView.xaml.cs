using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RulesDesk;

public partial class ImportView : UserControl
{
    private CancellationTokenSource? cancellation;
    private Task? modelOperation;
    private ReviewItem[] items = [];

    internal event EventHandler? ReferencesInstalled;
    internal bool IsBusy => cancellation is not null;

    public ImportView()
    {
        InitializeComponent();
        Server.ItemsSource = ModelServer.Presets;
        Server.SelectedIndex = 0;
        Topics.Visibility = Visibility.Collapsed;
    }

    internal async Task CancelAndWaitAsync()
    {
        if (cancellation is { } active)
            await active.CancelAsync();
        if (modelOperation is { } running)
            await running;
    }

    private void BrowsePdf(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "PDF documents (*.pdf)|*.pdf" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Pdf.Text = dialog.FileName;
    }

    private async void StartScan(object sender, RoutedEventArgs args)
    {
        if (cancellation is not null)
            return;
        if (string.IsNullOrWhiteSpace(Pdf.Text) || !System.IO.File.Exists(Pdf.Text.Trim()))
        {
            ScanStatus.Text = "Choose an existing rules PDF.";
            return;
        }
        if (ReadEndpoint() is not { } endpoint)
            return;
        var options = new PdfScanOptions(Optional(Model.Text), endpoint, Optional(Pages.Text), Optional(Book.Text));
        await RunModelOperationAsync(token => RunScanAsync(Pdf.Text.Trim(), options, token));
    }

    private void ChangeServer(object sender, SelectionChangedEventArgs args)
    {
        if (Server.SelectedItem is not ModelServer preset)
            return;
        ServerAddressLabel.Content = preset.Port.HasValue ? "Local server port" : "Loopback API URL";
        ServerAddress.Text = preset.Port?.ToString() ?? "http://127.0.0.1:8080/v1/";
    }

    private ModelEndpoint? ReadEndpoint()
    {
        try
        {
            var preset = (ModelServer)Server.SelectedItem;
            if (!preset.Port.HasValue)
                return preset.Connect(Optional(ServerAddress.Text));
            if (!int.TryParse(ServerAddress.Text, out int port) || port is < 1 or > 65535)
                throw new ArgumentException("Enter a server port from 1 to 65535.");
            return preset.Connect(portOverride: port);
        }
        catch (ArgumentException error)
        {
            ScanStatus.Text = error.Message;
            return null;
        }
    }

    private async void TestConnection(object sender, RoutedEventArgs args)
    {
        if (IsBusy || ReadEndpoint() is not { } endpoint)
            return;
        await RunModelOperationAsync(async token =>
        {
            ScanStatus.Text = "Testing structured output with a sample rule…";
            try
            {
                string model = await LocalModelClient.TestAsync(endpoint, Optional(Model.Text), token);
                ScanStatus.Text = $"Structured output verified with {model}.";
            }
            catch (OperationCanceledException)
            {
                ScanStatus.Text = token.IsCancellationRequested ? "Connection test cancelled." : "The model server timed out.";
            }
            catch (Exception error)
            {
                ScanStatus.Text = $"Connection test failed · {error.Message}";
            }
        });
    }

    private async Task RunModelOperationAsync(Func<CancellationToken, Task> run)
    {
        using var current = new CancellationTokenSource();
        cancellation = current;
        SetBusy(true);
        try
        {
            modelOperation = run(current.Token);
            await modelOperation;
        }
        finally
        {
            modelOperation = null;
            cancellation = null;
            SetBusy(false);
        }
    }

    private async Task RunScanAsync(string path, PdfScanOptions options, CancellationToken token)
    {
        string previousStatus = ScanStatus.Text;
        ScanStatus.Text = "Opening the PDF…";
        var progress = new Progress<string>(message =>
        {
            if (cancellation is not null && !token.IsCancellationRequested)
                ScanStatus.Text = message;
        });
        try
        {
            PdfScanResult result = await Task.Run(() => PdfImportService.ScanAsync(path, options, progress, token), token);
            token.ThrowIfCancellationRequested();
            items = result.Topics.Select(topic => new ReviewItem(topic, UpdateInstallButton)).ToArray();
            Topics.ItemsSource = items;
            Topics.Visibility = items.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Topics.SelectedIndex = items.Length > 0 ? 0 : -1;
            Setup.IsExpanded = items.Length == 0;
            string notes = string.Join(Environment.NewLine, result.Issues.Select(issue => $"Page {issue.Page} · {issue.Message}"));
            ScanStatus.Text = $"{items.Length} rules found across {result.PagesCompleted} pages." +
                (notes.Length > 0 ? $"{Environment.NewLine}{notes}" : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            ScanStatus.Text = items.Length > 0 ? $"Scan cancelled. Earlier review is still available.{Environment.NewLine}{previousStatus}"
                : "Scan cancelled.";
        }
        catch (Exception error)
        {
            ScanStatus.Text = $"Couldn’t scan the PDF · {error.GetBaseException().Message}";
        }
    }

    private async void CancelScan(object sender, RoutedEventArgs args)
    {
        CancelButton.IsEnabled = false;
        await CancelAndWaitAsync();
    }

    private void InstallSelected(object sender, RoutedEventArgs args)
    {
        if (cancellation is not null)
            return;
        ReviewItem[] selected = items.Where(item => item.Include && item.CanInclude).ToArray();
        if (selected.Any(item => string.IsNullOrWhiteSpace(item.Summary)))
        {
            ScanStatus.Text = "Give each selected rule a summary before installing.";
            return;
        }
        try
        {
            RuleReferenceStore.Install(selected.Select(item => ReviewTopic.CreateReference(item.Candidate!.Reference,
                item.Summary.Trim(), AliasText.Parse(item.Aliases))).ToArray());
            foreach (ReviewItem item in selected)
                item.Include = false;
            ReferencesInstalled?.Invoke(this, EventArgs.Empty);
            ScanStatus.Text = $"Installed {selected.Length} selected references.";
        }
        catch (Exception error)
        {
            ScanStatus.Text = $"Couldn’t install references · {error.GetBaseException().Message}";
        }
    }

    private void SetBusy(bool active)
    {
        Fields.IsEnabled = ScanButton.IsEnabled = TestButton.IsEnabled = Topics.IsEnabled = Details.IsEnabled = !active;
        CancelButton.IsEnabled = active;
        InstallButton.IsEnabled = !active && items.Any(item => item.Include && item.CanInclude);
    }

    private void UpdateInstallButton() =>
        InstallButton.IsEnabled = cancellation is null && items.Any(item => item.Include && item.CanInclude);

    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record LinkChoice(NethysCandidate Reference)
    {
        public string Label => $"{Reference.Title} · {Reference.Book} · {Reference.Category}";
    }

    private sealed class ReviewItem : INotifyPropertyChanged
    {
        private readonly Action changed;
        private LinkChoice? candidate;
        private bool include;

        public ReviewItem(ReviewTopic topic, Action changed)
        {
            this.changed = changed;
            Title = topic.Title;
            PageLabel = $"PDF pages {string.Join(", ", topic.Pages)}";
            Issue = topic.Issue;
            Summary = topic.Summary;
            Aliases = string.Join(Environment.NewLine, topic.Aliases);
            Candidates = topic.Match is { } match ? [new(match)]
                : topic.Candidates.Where(option => option.Remaster).Select(option => new LinkChoice(option)).ToArray();
            candidate = topic.Match is not null ? Candidates[0] : null;
            include = candidate is not null;
        }

        public string Title { get; }
        public string Label => Candidate is null ? $"{Title} · Needs link" : Title;
        public string PageLabel { get; }
        public string? Issue { get; }
        public LinkChoice[] Candidates { get; }
        public string Summary { get; set; }
        public string Aliases { get; set; }
        public bool CanInclude => Candidate is not null;
        public LinkChoice? Candidate
        {
            get => candidate;
            set
            {
                if (candidate == value)
                    return;
                candidate = value;
                if (candidate is null)
                    Include = false;
                Notify(nameof(Candidate));
                Notify(nameof(CanInclude));
                Notify(nameof(Label));
                changed();
            }
        }
        public bool Include
        {
            get => include;
            set
            {
                if (include == value)
                    return;
                include = value;
                Notify(nameof(Include));
                changed();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
    }
}
