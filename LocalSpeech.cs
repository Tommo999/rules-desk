using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Channels;
using Whisper.net;

namespace RulesDesk;

internal static class LocalSpeech
{
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin";
    private const string ModelSha256 = "A03779C86DF3323075F5E796CB2CE5029F00EC8869EEE3FDFB897AFE36C6D002";
    private const long ModelBytes = 147_964_211;
    private static readonly HttpClient Client = new();

    public static string ModelPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RulesDesk", "ggml-base.en.bin");

    public static bool HasModel => IsExpectedSize(ModelPath);

    public static WhisperFactory OpenModel(string path) =>
        WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseFlashAttention = true });

    public static WhisperProcessor CreateProcessor(WhisperFactory factory) => factory.CreateBuilder()
        .WithLanguage("en").WithNoContext().WithThreads(Math.Clamp(Environment.ProcessorCount, 1, 6)).Build();

    public static async Task DownloadAsync(IProgress<int> progress, CancellationToken token)
    {
        if (HasModel)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        string partial = $"{ModelPath}.{Guid.NewGuid():N}.part";
        try
        {
            using var response = await Client.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var remote = await response.Content.ReadAsStreamAsync(token);
            await using (var file = File.Open(partial, FileMode.CreateNew))
            {
                byte[] buffer = new byte[128 * 1024];
                int previousPercent = -1;
                int bytesRead;
                while ((bytesRead = await remote.ReadAsync(buffer, token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, bytesRead), token);
                    if (file.Length > ModelBytes)
                        throw new InvalidDataException("The model download is larger than expected.");
                    int percent = (int)(100 * file.Length / ModelBytes);
                    if (percent != previousPercent)
                        progress.Report(percent);
                    previousPercent = percent;
                }
                file.Position = 0;
                if (Convert.ToHexString(await SHA256.HashDataAsync(file, token)) != ModelSha256)
                    throw new InvalidDataException("The model download failed its integrity check.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, ModelPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private static bool IsExpectedSize(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length == ModelBytes;
    }

    public static async Task<string> TranscribeAsync(WhisperProcessor processor, float[] samples,
        CancellationToken token)
    {
        var parts = new List<string>();
        await foreach (var part in processor.ProcessAsync(samples, token))
        {
            string text = part.Text.Trim();
            if (text.Length != 0)
                parts.Add(text);
        }
        return string.Join(' ', parts);
    }
}

internal sealed record Transcription(AudioSource Source, string Text, long SpeechEnded, long ReadyAt,
    long TranscriptionStarted, long TranscriptionEnded);

internal static class ListeningSession
{
    public static async Task RunAsync(string? microphoneId, Action<AudioSource, string> status,
        Action<Transcription> transcript, CancellationToken token, AudioActivity activity)
    {
        token.ThrowIfCancellationRequested();
        using var factory = LocalSpeech.OpenModel(LocalSpeech.ModelPath);
        await using var processor = LocalSpeech.CreateProcessor(factory);
        token.ThrowIfCancellationRequested();

        var queue = Channel.CreateBounded<(AudioSource Source, SpeechSegment Segment)>(
            new BoundedChannelOptions(6) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
        using var capture = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationToken captureToken = capture.Token;
        Task mic = microphoneId is null ? Task.CompletedTask : Task.Run(() => AudioSources.RunMicrophoneAsync(
            microphoneId, state => status(AudioSource.Mic, state),
            segment => queue.Writer.TryWrite((AudioSource.Mic, segment)), captureToken,
            time => activity.Pulse(AudioSource.Mic, time)), captureToken);
        Task discord = Task.Run(() => AudioSources.RunDiscordAsync(state => status(AudioSource.Discord, state),
            segment => queue.Writer.TryWrite((AudioSource.Discord, segment)), captureToken,
            time => activity.Pulse(AudioSource.Discord, time)), captureToken);
        try
        {
            await foreach (var (source, segment) in queue.Reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(segment.SpeechEnded) > TimeSpan.FromSeconds(12))
                    continue;
                long started = Stopwatch.GetTimestamp();
                string text = await LocalSpeech.TranscribeAsync(processor, segment.Samples, token);
                if (!token.IsCancellationRequested && text.Length > 0)
                    transcript(new Transcription(source, text, segment.SpeechEnded, segment.ReadyAt, started,
                        Stopwatch.GetTimestamp()));
            }
        }
        finally
        {
            await capture.CancelAsync();
            try { await Task.WhenAll(mic, discord); }
            catch (OperationCanceledException) when (capture.IsCancellationRequested) { }
        }
    }
}
