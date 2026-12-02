using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;

namespace RulesDesk;

public partial class MainWindow : Window
{
    private ReferenceIndex index = new();
    private readonly RecentSuggestions recent = new();
    private readonly SessionTiming timing = new();
    private readonly ImportView importer;
    private readonly DispatcherTimer activityTimer;
    private readonly FoundryBridge foundryBridge = new();
    private Window? foundryDialog;
    private Task? foundryChange;
    private string foundryAddress = "http://127.0.0.1:18000";
    private AppPreferences preferences = AppPreferences.Load();
    private string micStatus = "Stopped", discordStatus = "Stopped";
    private readonly ObservableCollection<ReferenceCard> live = [];
    private readonly ObservableCollection<string> transcript = [];
    private Operation? active;
    private bool paused, closing, allowClose;

    public MainWindow()
    {
        InitializeComponent();
        importer = new ImportView();
        importer.ReferencesInstalled += (_, _) => ReloadLibrary();
        ImportHost.Content = importer;
        ApplyPreferences();
        activityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        activityTimer.Tick += (_, _) => UpdateActivity();
        LiveCards.ItemsSource = live;
        TranscriptLines.ItemsSource = transcript;
        RefreshMicrophones(this, new RoutedEventArgs());
        if (index.ImportError is { } error)
            SessionMessage.Text = error;
        UpdateControls();
        InitializeUpdates();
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
            ShowStatus(AudioSource.Mic, devices.Length == 0 ? "No active device" : paused ? "Paused" : "Stopped");
        }
        catch (Exception error)
        {
            ShowStatus(AudioSource.Mic, $"Unavailable · {error.Message}");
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
        ShowStatus(AudioSource.Mic, microphoneId is null ? "No active device" : "Connecting");
        ShowStatus(AudioSource.Discord, "Connecting");
        activityTimer.Start();
        await RunOperationAsync(operation, () => ListeningSession.RunAsync(microphoneId,
            (source, status) => Post(operation, () => ShowStatus(source, status)),
            speech => Post(operation, () => ShowTranscription(speech)),
            operation.Cancel.Token, operation.Activity));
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
                    ShowStatus(AudioSource.Mic, "Stopped");
                    ShowStatus(AudioSource.Discord, "Stopped");
                }
            }
        }
        finally
        {
            bool cancellationRequested = operation.Cancel.IsCancellationRequested;
            active = null;
            if (operation.Listening)
            {
                activityTimer.Stop();
                UpdateActivity();
            }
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
        ShowStatus(AudioSource.Mic, pause ? "Paused" : "Stopped");
        ShowStatus(AudioSource.Discord, pause ? "Paused" : "Stopped");
        if (!pause)
        {
            recent.Clear();
            timing.Clear();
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
        if (source == AudioSource.Mic)
            micStatus = status;
        else
            discordStatus = status;
        if (status != "Listening")
            active?.Activity.Clear(source);
        UpdateActivity();
        if (status == "Listening")
            SessionMessage.Text = "Speech is processed on this PC.";
    }

    private void UpdateActivity()
    {
        long now = Stopwatch.GetTimestamp();
        UpdateSource(AudioSource.Mic, micStatus, MicActivity, MicStatus);
        UpdateSource(AudioSource.Discord, discordStatus, DiscordActivity, DiscordStatus);

        void UpdateSource(AudioSource source, string status, TextBlock lamp, TextBlock label)
        {
            bool signal = status == "Listening" && active?.Activity.IsActive(source, now) == true;
            string indicator = signal ? "●" : "○";
            string message = $"{source} · {(signal ? "Receiving sound" : status)}";
            if (lamp.Text != indicator)
                lamp.Text = indicator;
            if (label.Text != message)
                label.Text = message;
        }
    }

    private void ShowTranscription(Transcription speech)
    {
        transcript.Insert(0, $"{speech.Source} · {speech.Text}");
        if (transcript.Count > 12)
            transcript.RemoveAt(transcript.Count - 1);
        var matches = index.Find(speech.Text, fromSpeech: true, allow: recent.CanSuggest)
            .Where(match => recent.ShouldShow(match.Reference.Url)).ToArray();
        if (matches.Length > 0)
        {
            var sample = TimingSample.From(speech, Stopwatch.GetTimestamp());
            timing.Add(speech.Source, sample);
            string caption = $"{speech.Source} · {sample.Total:0.0} s after speech";
            foreach (var match in matches.Reverse())
            {
                var card = new ReferenceCard(match.Reference, caption, match.Phrase);
                live.Insert(0, card);
                foundryBridge.Send(card.Foundry, live: true);
            }
        }
        while (live.Count > 12)
            live.RemoveAt(live.Count - 1);
        EmptyLive.Visibility = live.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchReferences(object sender, RoutedEventArgs args)
        => RefreshSearch();

    private void RefreshSearch()
    {
        IReadOnlyList<RuleReference> matches = index.Search(Query.Text);
        SearchCards.ItemsSource = matches.Select(reference => new ReferenceCard(reference, ""));
        SearchMessage.Text = string.IsNullOrWhiteSpace(Query.Text)
            ? "Enter a rule name or question, such as “getting back up”."
            : "No matching reference in the local index.";
        SearchMessage.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReloadLibrary()
    {
        var updated = new ReferenceIndex();
        if (updated.ImportError is { } error)
            SessionMessage.Text = error;
        index = updated;
        RefreshSearch();
    }

    private void ToggleTheme(object sender, RoutedEventArgs args)
    {
        preferences = preferences with { Dark = !preferences.Dark };
        ApplyPreferences();
        SavePreferences();
    }

    private void ToggleCompact(object sender, RoutedEventArgs args)
    {
        preferences = preferences with { Compact = !preferences.Compact };
        ApplyPreferences();
        SavePreferences();
    }

    private void ApplyPreferences()
    {
        var palettes = Application.Current.Resources.MergedDictionaries;
        string palette = preferences.Dark ? "Dark" : "Light";
        if (!palettes[0].Source.OriginalString.EndsWith($"/{palette}.xaml", StringComparison.Ordinal))
            palettes[0] = new ResourceDictionary
            {
                Source = new Uri($"/RulesDesk;component/Themes/{palette}.xaml", UriKind.Relative)
            };
        ThemeButton.Content = preferences.Dark ? "Light mode" : "Dark mode";
        CompactButton.Content = preferences.Compact ? "Full view" : "Compact";
        if (preferences.Compact && ResultsTabs.SelectedItem == ImportTab)
            ResultsTabs.SelectedIndex = 0;
        DeviceSetup.Visibility = ImportTab.Visibility = TimingButton.Visibility =
            preferences.Compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SavePreferences()
    {
        try { preferences.Save(); }
        catch (Exception error) { SessionMessage.Text = $"Couldn’t save display preferences · {error.GetBaseException().Message}"; }
    }

    private void EditAliases(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: ReferenceCard card })
            return;
        var dialog = CreateDialog($"Aliases for {card.Reference.Title}", out var body);
        body.Children.Add(new TextBlock { Text = "Enter one spoken phrase per line." });
        var editor = new TextBox
        {
            Text = string.Join(Environment.NewLine, card.Reference.Aliases), TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 120, Margin = new Thickness(0, 8, 0, 12)
        };
        System.Windows.Automation.AutomationProperties.SetName(editor, "Aliases");
        body.Children.Add(editor);
        var buttons = new WrapPanel();
        body.Children.Add(buttons);
        var errorText = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
        body.Children.Add(errorText);
        var save = new Button { Content = "Save aliases", Margin = new Thickness(0, 0, 6, 0) };
        var reset = new Button { Content = "Reset aliases", Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        buttons.Children.Add(save);
        buttons.Children.Add(reset);
        buttons.Children.Add(cancel);
        save.Click += (_, _) => Apply(AliasText.Parse(editor.Text));
        reset.Click += (_, _) => Apply(null);
        dialog.Loaded += (_, _) => editor.Focus();
        dialog.ShowDialog();

        void Apply(string[]? aliases)
        {
            try
            {
                AliasOverrides.Update(AliasOverrides.Path, card.Reference.Url, aliases);
                ReloadLibrary();
                recent.ForgetShown(card.Reference.Url);
                RemoveLiveCards(card.Reference.Url);
                dialog.Close();
            }
            catch (Exception error) { errorText.Text = $"Couldn’t update aliases · {error.GetBaseException().Message}"; }
        }
    }

    private void DismissReference(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ReferenceCard card })
        {
            recent.Dismiss(card.Reference.Url);
            RemoveLiveCards(card.Reference.Url);
        }
    }

    private void RemoveLiveCards(Uri url)
    {
        foreach (var card in live.Where(card => card.Reference.Url.AbsoluteUri == url.AbsoluteUri).ToArray())
            live.Remove(card);
        EmptyLive.Visibility = live.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowTiming(object sender, RoutedEventArgs args)
    {
        var dialog = CreateDialog("Suggestion timing", out var body);
        foreach (var source in Enum.GetValues<AudioSource>())
            body.Children.Add(new TextBlock { Text = timing.Describe(source), Margin = new Thickness(0, 0, 0, 12) });
        body.Children.Add(new Button { Content = "Close", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Left });
        dialog.ShowDialog();
    }

    private Window CreateDialog(string title, out StackPanel body)
    {
        body = new StackPanel { Margin = new Thickness(16) };
        var dialog = new Window
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 380,
            SizeToContent = SizeToContent.Height, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            FontFamily = FontFamily, FontSize = FontSize, Content = body
        };
        dialog.SetResourceReference(BackgroundProperty, "BackgroundBrush");
        dialog.SetResourceReference(ForegroundProperty, "InkBrush");
        return dialog;
    }

    private void ShowFoundryConnection(object sender, RoutedEventArgs args)
    {
        if (foundryDialog is { } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = CreateDialog("Foundry Connection", out var body);
        foundryDialog = dialog;
        body.Children.Add(new TextBlock { Text = "Foundry world address" });
        var address = new TextBox { Text = foundryAddress, Margin = new Thickness(0, 5, 0, 12) };
        System.Windows.Automation.AutomationProperties.SetName(address, "Foundry world address");
        body.Children.Add(address);
        body.Children.Add(new TextBlock
        {
            Text = "Open Rules Desk in your GM tab, select Connect, and enter the pairing code from this window.",
            Margin = new Thickness(0, 0, 0, 9)
        });
        var status = new TextBlock();
        var error = new TextBlock { Margin = new Thickness(0, 6, 0, 0) };
        var code = new TextBox
        {
            IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            Margin = new Thickness(0, 6, 0, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(code, "Pairing code");
        body.Children.Add(status);
        body.Children.Add(code);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var toggle = new Button { Margin = new Thickness(0, 0, 6, 0) };
        var renew = new Button { Content = "New pairing code" };
        actions.Children.Add(toggle);
        actions.Children.Add(renew);
        body.Children.Add(actions);
        body.Children.Add(error);
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        refresh.Tick += (_, _) => Update();
        toggle.Click += async (_, _) =>
        {
            if (foundryChange is not null || closing)
                return;
            error.Text = "";
            foundryAddress = address.Text;
            foundryChange = foundryBridge.IsRunning
                ? foundryBridge.DisposeAsync().AsTask()
                : foundryBridge.StartAsync(foundryAddress);
            Update();
            try { await foundryChange; }
            catch (Exception failure) { error.Text = failure.GetBaseException().Message; }
            finally { foundryChange = null; Update(); }
        };
        renew.Click += (_, _) => { foundryBridge.RenewCode(); Update(); };
        dialog.Closed += (_, _) => { refresh.Stop(); foundryDialog = null; };
        Update();
        dialog.Show();
        refresh.Start();

        void Update()
        {
            var state = foundryBridge.Snapshot();
            bool running = foundryBridge.IsRunning;
            bool busy = foundryChange is not null;
            address.IsEnabled = !running && !busy;
            toggle.IsEnabled = !busy;
            toggle.Content = running ? "Disconnect and stop" : "Start pairing";
            renew.Visibility = running && !state.Connected ? Visibility.Visible : Visibility.Collapsed;
            renew.IsEnabled = !busy;
            status.Text = state.Connected ? $"Connected · {state.World}" : !running ? "Bridge stopped"
                : state.Code is not null ? "Waiting for GM tab · code expires after five minutes"
                : "Waiting for GM tab · generate a new pairing code";
            code.Visibility = state.Code is null ? Visibility.Collapsed : Visibility.Visible;
            if (code.Text != state.Code)
                code.Text = state.Code ?? "";
        }
    }

    private void SendToFoundry(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ReferenceCard card })
            SessionMessage.Text = foundryBridge.Send(card.Foundry, live: false)
                ? $"Sent {card.Reference.Title} to the GM queue."
                : "Couldn’t send the card. Check Foundry Connection or copy the card instead.";
    }

    private void CopyFoundryCard(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: ReferenceCard card })
            return;
        try
        {
            Clipboard.SetText(System.Text.Json.JsonSerializer.Serialize(card.Foundry, RuleReferenceStore.Json));
            SessionMessage.Text = "Foundry card copied. Paste it in the Foundry GM window.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SessionMessage.Text = "Clipboard is busy. Try copying the card again.";
        }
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
        if (!allowClose && (active is not null || importer.IsBusy || foundryBridge.IsRunning || foundryChange is not null))
        {
            args.Cancel = true;
            if (closing)
                return;
            closing = true;
            Task cancelImport = importer.CancelAndWaitAsync();
            if (active is { } operation)
                await EndOperationAsync(operation, pause: false);
            await cancelImport;
            if (foundryChange is { } changing)
            {
                try { await changing; }
                catch (Exception) { /* The connection dialog reports startup errors. */ }
            }
            await foundryBridge.DisposeAsync();
            allowClose = true;
            Close();
            return;
        }
        activityTimer.Stop();
        base.OnClosing(args);
    }

    private sealed record ReferenceCard(RuleReference Reference, string Timing, string? MatchedPhrase = null)
    {
        public FoundryCard Foundry { get; } = FoundryCard.From(Reference);
    }

    private sealed class Operation(bool listening)
    {
        public bool Listening { get; } = listening;
        public AudioActivity Activity { get; } = new();
        public CancellationTokenSource Cancel { get; } = new();
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
