using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Velopack;

namespace RulesDesk;

public partial class MainWindow
{
    private const string ReleasesPage = "https://github.com/Tommo999/rules-desk/releases";
    private UpdateManager? updates;
    private UpdateInfo? availableUpdate;
    private Task? checkingUpdates;

    private void InitializeUpdates()
    {
        string feed = ReleasesPage + "/latest/download/";
#if RELEASE_SMOKE_TEST
        feed = "http://127.0.0.1:42820/";
#endif
        var manager = new UpdateManager(feed);
        if (!manager.IsInstalled || manager.IsPortable)
            return;

        updates = manager;
        UpdatesButton.Content = "Updates";
        Loaded += (_, _) => checkingUpdates ??= CheckForUpdateAsync(manager, status: null);
    }

    private async Task CheckForUpdateAsync(UpdateManager manager, TextBlock? status)
    {
        if (status is not null)
            status.Text = "Checking for updates…";
        try
        {
            availableUpdate = await manager.CheckForUpdatesAsync();
            if (status is not null && availableUpdate is null && manager.UpdatePendingRestart is null)
                status.Text = "Rules Desk is up to date.";
        }
        catch (Exception error)
        {
            if (status is not null)
                status.Text = $"Couldn’t check for updates · {error.GetBaseException().Message}";
            return;
        }
        var candidate = manager.UpdatePendingRestart ?? availableUpdate?.TargetFullRelease;
        UpdatesButton.Content = candidate is null ? "Updates" : "Update available";
    }

    private void ShowUpdates(object sender, RoutedEventArgs args)
    {
        if (updates is not { } manager)
        {
            OpenReleases(ReleasesPage);
            return;
        }

        var dialog = CreateDialog("Rules Desk updates", out var body);
        var status = new TextBlock { Margin = new Thickness(0, 6, 0, 8) };
        var notes = new ScrollViewer { MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var notesText = new TextBlock();
        notes.Content = notesText;
        var actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        var check = new Button { Content = "Check for updates", Margin = new Thickness(0, 0, 6, 5) };
        var download = new Button { Content = "Download", Margin = new Thickness(0, 0, 6, 5) };
        var restart = new Button { Content = "Install and restart", Margin = new Thickness(0, 0, 6, 5) };
        var releases = new Button { Content = "View releases", Margin = new Thickness(0, 0, 6, 5) };
        var cancel = new Button { Content = "Cancel download", Margin = new Thickness(0, 0, 6, 5) };
        body.Children.Add(new TextBlock { Text = $"Installed version {manager.CurrentVersion}" });
        body.Children.Add(status);
        body.Children.Add(notes);
        body.Children.Add(actions);
        foreach (Button button in new[] { check, download, restart, cancel, releases })
            actions.Children.Add(button);

        CancellationTokenSource? downloading = null;
        bool busy = false;
        void Refresh(bool showCandidateStatus = true)
        {
            var pending = manager.UpdatePendingRestart;
            var candidate = pending ?? availableUpdate?.TargetFullRelease;
            check.IsEnabled = !busy;
            download.Visibility = pending is null && availableUpdate is not null ? Visibility.Visible : Visibility.Collapsed;
            download.IsEnabled = !busy;
            restart.Visibility = pending is not null ? Visibility.Visible : Visibility.Collapsed;
            restart.IsEnabled = !busy;
            cancel.Visibility = downloading is not null ? Visibility.Visible : Visibility.Collapsed;
            notesText.Text = candidate?.NotesMarkdown?.Trim() ?? "";
            notes.Visibility = notesText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (showCandidateStatus && candidate is not null && !busy)
                status.Text = pending is null ? $"Version {candidate.Version} is available."
                    : $"Version {pending.Version} is downloaded and ready to install.";
        }

        dialog.Loaded += async (_, _) =>
        {
            busy = checkingUpdates is { IsCompleted: false };
            Refresh();
            if (busy)
            {
                status.Text = "Checking for updates…";
                await checkingUpdates!;
                busy = false;
                status.Text = "";
                Refresh();
            }
        };
        check.Click += async (_, _) =>
        {
            busy = true;
            Refresh();
            checkingUpdates = CheckForUpdateAsync(manager, status);
            await checkingUpdates;
            busy = false;
            Refresh(showCandidateStatus: !status.Text.StartsWith("Couldn’t check", StringComparison.Ordinal));
        };
        download.Click += async (_, _) =>
        {
            if (availableUpdate is not { } selected)
                return;
            using var downloadToken = new CancellationTokenSource();
            downloading = downloadToken;
            busy = true;
            Refresh();
            status.Text = "Downloading…";
            var progress = new Progress<int>(percent =>
            {
                if (downloading == downloadToken && !downloadToken.IsCancellationRequested)
                    status.Text = $"Downloading · {percent}%";
            });
            string? failure = null;
            try
            {
                await manager.DownloadUpdatesAsync(selected, percent => ((IProgress<int>)progress).Report(percent),
                    downloadToken.Token);
            }
            catch (OperationCanceledException) when (downloadToken.IsCancellationRequested)
            {
                failure = "Download cancelled.";
            }
            catch (Exception error)
            {
                failure = $"Couldn’t download the update. Check for updates and try again. {error.GetBaseException().Message}";
            }
            finally
            {
                downloading = null;
                busy = false;
                Refresh();
            }
            if (failure is not null)
                status.Text = failure;
        };
        cancel.Click += (_, _) => downloading?.Cancel();
        dialog.Closing += (_, e) =>
        {
            if (downloading is not null)
            {
                e.Cancel = true;
                downloading.Cancel();
            }
        };
        restart.Click += (_, _) =>
        {
            if (active is not null || importer.IsBusy || foundryChange is not null || closing)
            {
                status.Text = "Finish listening, downloading the speech model, or using PDF Import before restarting.";
                return;
            }
            if (manager.UpdatePendingRestart is not { } pending)
            {
                Refresh();
                return;
            }
            try
            {
                if (!foundryBridge.TryBeginUpdate(() => manager.WaitExitThenApplyUpdates(pending, restart: true)))
                {
                    status.Text = "Disconnect Foundry before restarting Rules Desk.";
                    return;
                }
            }
            catch (Exception error)
            {
                status.Text = $"Couldn’t schedule the restart · {error.GetBaseException().Message}";
                return;
            }
            dialog.Close();
            Close();
        };
        releases.Click += (_, _) =>
        {
            var candidate = manager.UpdatePendingRestart ?? availableUpdate?.TargetFullRelease;
            OpenReleases(candidate is null ? ReleasesPage : $"{ReleasesPage}/tag/v{candidate.Version}");
        };
        Refresh();
        dialog.ShowDialog();
    }

    private void OpenReleases(string address)
    {
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception error) { SessionMessage.Text = $"Couldn’t open GitHub Releases · {error.Message}"; }
    }
}
