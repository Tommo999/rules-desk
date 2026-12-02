using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RulesDesk;

internal enum AudioSource { Mic, Discord }
internal sealed record Microphone(string Id, string Name);

internal static class AudioSources
{
    public static (Microphone[] Devices, string? DefaultId) ListMicrophones()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = new List<Microphone>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
                devices.Add(new Microphone(device.ID, device.FriendlyName));
        }

        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
            return (devices.ToArray(), null);

        using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        return (devices.ToArray(), defaultDevice.ID);
    }

    public static async Task RunMicrophoneAsync(string deviceId, Action<string> status,
        Action<SpeechSegment> onSpeech, CancellationToken token, Action<long>? onActivity = null)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDevice(deviceId);
                await using var recorder = new WasapiRecorderBuilder().WithDevice(device)
                    .WithFormat(new WaveFormat(SpeechSegmenter.OutputRate, 16, 1))
                    .WithBufferLength(50).Build();
                await CaptureAsync(recorder, status, onSpeech, token, onActivity);
                return;
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                status($"Unavailable · {error.Message}");
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
    }

    public static async Task RunDiscordAsync(Action<string> status, Action<SpeechSegment> onSpeech,
        CancellationToken token, Action<long>? onActivity = null)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            status("Process capture requires Windows 11");
            return;
        }

        while (!token.IsCancellationRequested)
        {
            try
            {
                using var process = FindDiscord();
                if (process is null)
                {
                    status("Waiting for Discord desktop");
                }
                else
                {
                    using var capture = CancellationTokenSource.CreateLinkedTokenSource(token);
                    await using var recorder = await new WasapiRecorderBuilder()
                        .WithProcessLoopback((uint)process.Id, ProcessLoopbackMode.IncludeTargetProcessTree)
                        .WithFormat(new WaveFormat(44100, 16, 2)).WithBufferLength(50).BuildAsync();
                    Task recording = CaptureAsync(recorder, status, onSpeech, capture.Token, onActivity);
                    Task exited = process.WaitForExitAsync(capture.Token);
                    try
                    {
                        await await Task.WhenAny(recording, exited);
                    }
                    finally
                    {
                        await capture.CancelAsync();
                        try { await Task.WhenAll(recording, exited); }
                        catch (OperationCanceledException) when (capture.IsCancellationRequested) { }
                    }
                    if (!token.IsCancellationRequested)
                        status("Reconnecting");
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                status($"Reconnecting · {error.Message}");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
    }

    private static Process? FindDiscord()
    {
        foreach (string name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
        {
            Process[] candidates = Process.GetProcessesByName(name);
            Process? selected = null;
            DateTime oldest = DateTime.MaxValue;
            foreach (Process candidate in candidates)
            {
                try
                {
                    // Discord's main Electron process launches the other processes with the same name.
                    DateTime started = candidate.StartTime;
                    if (started < oldest)
                    {
                        oldest = started;
                        selected = candidate;
                    }
                }
                catch (InvalidOperationException) { /* Exited during discovery. */ }
                catch (System.ComponentModel.Win32Exception) { /* Exited or inaccessible. */ }
            }

            foreach (Process candidate in candidates)
                if (candidate != selected)
                    candidate.Dispose();
            if (selected is not null)
                return selected;
        }
        return null;
    }

    internal static async Task CaptureAsync(WasapiRecorder recorder, Action<string> status,
        Action<SpeechSegment> onSpeech, CancellationToken token, Action<long>? onActivity = null)
    {
        token.ThrowIfCancellationRequested();
        var segmenter = new SpeechSegmenter(recorder.WaveFormat.SampleRate, recorder.WaveFormat.Channels,
            segment => { if (!token.IsCancellationRequested) onSpeech(segment); }, onActivity);
        var gate = new object();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.RecordingStopped += (_, args) =>
        {
            if (args.Exception is { } error)
                stopped.TrySetException(error);
            else
                stopped.TrySetResult();
        };
        recorder.DataAvailable += (buffer, _, _, _) =>
        {
            lock (gate)
                segmenter.Write(buffer, Stopwatch.GetTimestamp());
        };

        recorder.StartRecording();
        using var stopCapture = token.Register(recorder.StopRecording);
        status("Listening");

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(60));
        while (!stopped.Task.IsCompleted && await timer.WaitForNextTickAsync())
        {
            if (!token.IsCancellationRequested)
            {
                lock (gate)
                    segmenter.FlushIfIdle(Stopwatch.GetTimestamp());
            }
        }
        await stopped.Task;
        token.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Audio capture ended.");
    }
}
