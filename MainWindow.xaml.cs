using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;

namespace RulesDesk;

public partial class MainWindow : Window
{
    private readonly ReferenceIndex index = new();
    private readonly RecentSuggestions recent = new();
    private readonly ObservableCollection<ReferenceCard> live = [];
    private readonly ObservableCollection<string> transcript = [];
    private Operation? active;
    private bool paused, closing, allowClose;

    public MainWindow()
    {
        InitializeComponent();
        LiveCards.ItemsSource = live;
        TranscriptLines.ItemsSource = transcript;
        RefreshMicrophones(this, new RoutedEventArgs());
        if (index.ImportError is { } error)
            SessionMessage.Text = error;
        UpdateControls();
    }

    private void RefreshMicrophones(object sender, RoutedEventArgs args)
    {
        try
        {
            string? selectedId = (Microphones.SelectedItem as Microphone)?.Id;
            var (devices, defaultId) = AudioSources.ListMicrophones();
            Microphones.ItemsSource = devices;
            Microphones.SelectedItem = devices.FirstOrDefault(device => device.Id == selectedId)
                ?? devices.FirstOrDefault(device => device.Id == defaultId) ?? devices.FirstOrDefault();
            MicStatus.Text = devices.Length == 0 ? "Mic · No active device" : paused ? "Mic · Paused" : "Mic · Stopped";
        }
        catch (Exception error)
        {
            MicStatus.Text = $"Mic · {error.Message}";
        }
    }

    private async void DownloadModel(object sender, RoutedEventArgs args)
    {
        var operation = BeginOperation(listening: false);
        SessionMessage.Text = "Downloading the English model (148 MB)…";
        var progress = new Progress<int>(percent =>
        {
            if (active == operation && !operation.Cancel.IsCancellationRequested)
                SessionMessage.Text = $"Downloading the English model · {percent}%";
        });
        await RunOperationAsync(operation,
            () => LocalSpeech.DownloadAsync(progress, operation.Cancel.Token),
            "Model ready. Start listening when your group is ready.");
    }

    private async void ToggleListening(object sender, RoutedEventArgs args)
    {
        if (active is { Listening: true } running)
        {
            await EndOperationAsync(running, pause: true);
            return;
        }
        if (active is not null || !LocalSpeech.HasModel)
            return;

        string? microphoneId = (Microphones.SelectedItem as Microphone)?.Id;
        var operation = BeginOperation(listening: true);
        paused = false;
        ResultsTabs.SelectedIndex = 0;
        SessionMessage.Text = "Loading the model and opening audio sources…";
        MicStatus.Text = microphoneId is null ? "Mic · No active device" : "Mic · Connecting";
        DiscordStatus.Text = "Discord · Connecting";
        await RunOperationAsync(operation, () => ListeningSession.RunAsync(microphoneId,
            (source, status) => Post(operation, () => ShowStatus(source, status)),
            speech => Post(operation, () => ShowTranscription(speech)),
            operation.Cancel.Token));
    }

    private async void StopListening(object sender, RoutedEventArgs args)
    {
        if (active is { } running)
            await EndOperationAsync(running, pause: false);
        else
            ResetSession(pause: false);
    }

    private Operation BeginOperation(bool listening)
    {
        var operation = new Operation(listening);
        active = operation;
        UpdateControls();
        return operation;
    }

    private async Task RunOperationAsync(Operation operation, Func<Task> work, string? success = null)
    {
        try
        {
            await Task.Run(work, operation.Cancel.Token);
            if (success is not null && !operation.Cancel.IsCancellationRequested)
                SessionMessage.Text = success;
        }
        catch (OperationCanceledException) when (operation.Cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!operation.Cancel.IsCancellationRequested)
            {
                SessionMessage.Text = error.GetBaseException().Message;
                if (operation.Listening)
                {
                    MicStatus.Text = "Mic · Stopped";
                    DiscordStatus.Text = "Discord · Stopped";
                }
            }
        }
        finally
        {
            bool cancellationRequested = operation.Cancel.IsCancellationRequested;
            active = null;
            operation.Cancel.Dispose();
            operation.Finished.TrySetResult();
            if (!cancellationRequested)
                UpdateControls();
        }
    }

    private async Task EndOperationAsync(Operation operation, bool pause)
    {
        ListenButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        SessionMessage.Text = operation.Listening ? "Stopping audio capture…" : "Cancelling download…";
        await operation.Cancel.CancelAsync();
        await operation.Finished.Task;
        if (operation.Listening)
            ResetSession(pause);
        else
        {
            SessionMessage.Text = LocalSpeech.HasModel ? "Model ready." : "Model download cancelled.";
            UpdateControls();
        }
    }

    private void ResetSession(bool pause)
    {
        paused = pause;
        MicStatus.Text = pause ? "Mic · Paused" : "Mic · Stopped";
        DiscordStatus.Text = pause ? "Discord · Paused" : "Discord · Stopped";
        if (!pause)
        {
            recent.Clear();
            live.Clear();
            transcript.Clear();
            EmptyLive.Visibility = Visibility.Visible;
        }
        SessionMessage.Text = pause ? "Paused. Resume when ready." : "Listening stopped.";
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool hasModel = LocalSpeech.HasModel;
        ListenButton.Content = active?.Listening == true ? "Pause" : paused ? "Resume" : "Start listening";
        ListenButton.IsEnabled = !closing && (active?.Listening == true || (active is null && hasModel));
        StopButton.Content = active?.Listening == false ? "Cancel" : "Stop";
        StopButton.IsEnabled = !closing && (active is not null || paused || transcript.Count > 0);
        DownloadButton.Visibility = hasModel ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.IsEnabled = active is null && !closing;
        Microphones.IsEnabled = RefreshButton.IsEnabled = active is null && !closing;
        if (SessionMessage.Text.Length == 0)
            SessionMessage.Text = hasModel ? "Ready for local transcription." : "Download the English model to enable local transcription.";
    }

    private void Post(Operation operation, Action body) => Dispatcher.BeginInvoke(() =>
    {
        if (active == operation && !operation.Cancel.IsCancellationRequested)
            body();
    });

    private void ShowStatus(AudioSource source, string status)
    {
        var label = source == AudioSource.Mic ? MicStatus : DiscordStatus;
        label.Text = $"{source} · {status}";
        if (status == "Listening")
            SessionMessage.Text = "Speech is processed on this PC.";
    }

    private void ShowTranscription(Transcription speech)
    {
        transcript.Insert(0, $"{speech.Source} · {speech.Text}");
        if (transcript.Count > 12)
            transcript.RemoveAt(transcript.Count - 1);
        var matches = index.Search(speech.Text, fromSpeech: true)
            .Where(reference => recent.ShouldShow(reference.Url)).ToArray();
        string timing = $"{speech.Source} · {Stopwatch.GetElapsedTime(speech.SpeechEnded).TotalSeconds:0.0} s after speech";
        foreach (var match in matches.Reverse())
            live.Insert(0, new ReferenceCard(match, timing));
        while (live.Count > 12)
            live.RemoveAt(live.Count - 1);
        EmptyLive.Visibility = live.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchReferences(object sender, RoutedEventArgs args)
    {
        IReadOnlyList<RuleReference> matches = index.Search(Query.Text);
        SearchCards.ItemsSource = matches.Select(reference => new ReferenceCard(reference, ""));
        SearchMessage.Text = string.IsNullOrWhiteSpace(Query.Text)
            ? "Enter a rule name or question, such as “getting back up”."
            : "No matching reference in the local index.";
        SearchMessage.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchOnEnter(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter)
            SearchReferences(sender, args);
    }

    private void OpenReference(object sender, RequestNavigateEventArgs args)
    {
        args.Handled = true;
        if (args.Uri.Scheme != Uri.UriSchemeHttps)
            return;
        try { Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception error) { SessionMessage.Text = $"Couldn't open the browser · {error.Message}"; }
    }

    protected override async void OnClosing(CancelEventArgs args)
    {
        if (!allowClose && active is { } operation)
        {
            args.Cancel = true;
            if (closing)
                return;
            closing = true;
            await EndOperationAsync(operation, pause: false);
            allowClose = true;
            Close();
            return;
        }
        base.OnClosing(args);
    }

    private sealed record ReferenceCard(RuleReference Reference, string Timing);

    private sealed class Operation(bool listening)
    {
        public bool Listening { get; } = listening;
        public CancellationTokenSource Cancel { get; } = new();
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
