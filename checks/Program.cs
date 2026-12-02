using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Text.Json;
using System.Windows;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using RulesDesk;

internal static class Program
{
    private static readonly ReferenceIndex Index = new(null);

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["play", string audio, string signal])
        {
            using var ready = EventWaitHandle.OpenExisting(signal);
            if (ready.WaitOne(TimeSpan.FromSeconds(15)))
            {
                using var playback = new SoundPlayer(audio);
                playback.PlaySync();
            }
            return;
        }

        CheckReferenceSearch();
        CheckImportedReferences();
        CheckSegmentation();
        CheckWindow();

        if (args is [string model, string wave])
            CheckSpeechAsync(model, wave).GetAwaiter().GetResult();
        else if (args is ["loopback", string loopbackModel, string loopbackWave])
            CheckLoopbackAsync(loopbackModel, loopbackWave).GetAwaiter().GetResult();
    }

    private static void CheckReferenceSearch()
    {
        CheckExample("Does getting back up trigger Reactive Strike?");
        CheckExample("Wait does getting back up trigger attack of opportunity.");
        Require(Index.Search("He is prone and I can stand by the doorway.", true).Count == 0,
            "Narration should stay quiet.");
        Require(Index.Search("stand", false).Single().Title == "Stand", "Manual search must work without a question.");
        Require(Index.Search("reactive str", false).Single().Title == "Reactive Strike", "Partial manual search failed.");
        Require(Index.Search("spring 2026 errata", false).Single().Source == "Paizo · Article", "Paizo article failed.");
        Require(Index.Search("zebra", false).Count == 0, "Unmatched queries should stay empty.");

        var clock = new TestClock();
        var recent = new RecentSuggestions(clock);
        Uri stand = Index.Search("stand").Single().Url;
        Require(recent.ShouldShow(stand) && !recent.ShouldShow(stand), "Repeat should be suppressed.");
        clock.Ticks += 29;
        Require(!recent.ShouldShow(stand), "Repeat was shown too soon.");
        clock.Ticks++;
        Require(recent.ShouldShow(stand), "Repeat should be allowed after 30 seconds.");
        recent.Clear();
        Require(recent.ShouldShow(stand), "New session should clear duplicate suppression.");
        Console.WriteLine("PASS reference matching, source labels and cooldown");
    }

    private static void CheckExample(string spoken)
    {
        string[] titles = Index.Search(spoken, true).Select(reference => reference.Title).ToArray();
        Require(titles.Contains("Stand") && titles.Contains("Reactive Strike"), $"Unexpected matches for: {spoken}");
    }

    private static void CheckImportedReferences()
    {
        string path = Path.GetTempFileName();
        try
        {
            var stand = Index.Search("stand").Single();
            var figment = new RuleReference("Figment", "Archives of Nethys · Player Core",
                new Uri("https://2e.aonprd.com/Spells.aspx?ID=1528"), "Creates a small illusion.",
                ["brief illusion"]);
            var importedStand = stand with { Reason = "A generated description.", Aliases = ["rise to your feet"] };
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { figment, importedStand }, RuleReferenceStore.Json));
            var withImports = new ReferenceIndex(path);
            Require(withImports.Search("Can I cast a brief illusion?", true).Single().Title == "Figment",
                "Imported aliases must work in live search.");
            Require(withImports.Search("rise to your feet").Single().Reason == stand.Reason,
                "Imported aliases must preserve existing curated wording.");

            File.WriteAllText(path, "null");
            var invalid = new ReferenceIndex(path);
            Require(invalid.ImportError is not null && invalid.Search("stand").Single().Title == "Stand",
                "A broken user index must leave the bundled index available.");
            Console.WriteLine("PASS imported references, alias merging and invalid-file fallback");
        }
        finally { File.Delete(path); }
    }

    private static void CheckSegmentation()
    {
        var captured = new List<SpeechSegment>();
        var segmenter = new SpeechSegmenter(44100, 2, captured.Add);
        byte[] frame = new byte[882 * 4];
        long now = Stopwatch.GetTimestamp();
        segmenter.Write(frame, now);
        for (int offset = 0; offset < frame.Length; offset += 2)
            BinaryPrimitives.WriteInt16LittleEndian(frame.AsSpan(offset), 2500);
        for (int i = 0; i < 10; i++)
            segmenter.Write(frame, now);
        segmenter.FlushIfIdle(now + Stopwatch.Frequency / 4);
        Require(captured.Count == 0, "Speech flushed too early.");
        segmenter.FlushIfIdle(now + Stopwatch.Frequency / 2);
        Require(captured.Count == 1 && captured[0].Samples.Length == 11 * 320, "Speech boundary or resampling mismatch.");
        segmenter.FlushIfIdle(now + Stopwatch.Frequency);
        Require(captured.Count == 1, "An idle stream should not replay the last segment.");
        Console.WriteLine("PASS stereo resampling and idle speech segmentation");
    }

    private static void CheckWindow()
    {
        var window = new MainWindow();
        window.Measure(new Size(454, 765));
        Require(window.FindName("ListenButton") is not null && window.FindName("Query") is not null,
            "Window failed to load its listening and search controls.");
        window.Close();
        Console.WriteLine("PASS WPF window loads");
    }

    private static async Task CheckSpeechAsync(string model, string wave)
    {
        using var input = new WaveFileReader(wave);
        Require(input.WaveFormat.SampleRate == 16000 && input.WaveFormat.Channels == 1
            && input.WaveFormat.BitsPerSample == 16, "Use a 16 kHz mono PCM WAV.");

        var captured = new List<SpeechSegment>();
        var segmenter = new SpeechSegmenter(16000, 1, captured.Add);
        long audioStart = Stopwatch.GetTimestamp();
        var buffer = new byte[640];
        int read;
        long latest = audioStart;
        while ((read = input.Read(buffer)) > 0)
        {
            latest = audioStart + (long)(Stopwatch.Frequency * input.Position / 32000d);
            segmenter.Write(buffer.AsSpan(0, read), latest);
        }
        segmenter.FlushIfIdle(latest + Stopwatch.Frequency);
        Require(captured.Count == 1, $"Expected one utterance, found {captured.Count}.");

        using var factory = LocalSpeech.OpenModel(model);
        await using var processor = LocalSpeech.CreateProcessor(factory);
        long before = Stopwatch.GetTimestamp();
        string result = await LocalSpeech.TranscribeAsync(processor, captured.Single().Samples, CancellationToken.None);
        CheckExample(result);
        Console.WriteLine($"PASS local transcription and lookup in {Stopwatch.GetElapsedTime(before).TotalSeconds:0.00}s: {result}");
    }

    private static async Task CheckLoopbackAsync(string model, string wave)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            throw new PlatformNotSupportedException("Use Windows 11 for the loopback check.");
        using var factory = LocalSpeech.OpenModel(model);
        await using var processor = LocalSpeech.CreateProcessor(factory);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        string signal = $@"Local\RulesDeskChecks-{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, signal);
        var startInfo = new ProcessStartInfo(Environment.ProcessPath!);
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
            startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (string argument in new[] { "play", Path.GetFullPath(wave), signal })
            startInfo.ArgumentList.Add(argument);
        using var target = Process.Start(startInfo)!;
        await using var recorder = await new WasapiRecorderBuilder()
            .WithProcessLoopback((uint)target.Id, ProcessLoopbackMode.IncludeTargetProcessTree)
            .WithFormat(new WaveFormat(44100, 16, 2)).WithBufferLength(50).BuildAsync();
        var segment = new TaskCompletionSource<SpeechSegment>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task capture = AudioSources.CaptureAsync(recorder, _ => { }, speech => segment.TrySetResult(speech), cancellation.Token);
        try
        {
            await Task.Delay(250, cancellation.Token);
            using var playback = new SoundPlayer(wave);
            await Task.Run(playback.PlaySync, cancellation.Token);
            await Task.Delay(650, cancellation.Token);
            Require(!segment.Task.IsCompleted, "Audio from outside the target process was captured.");
            Console.WriteLine("PASS process loopback excluded another app's playback");
            ready.Set();
            if (await Task.WhenAny(segment.Task, capture) == capture)
                await capture;
            var speech = await segment.Task.WaitAsync(cancellation.Token);
            string result = await LocalSpeech.TranscribeAsync(processor, speech.Samples, cancellation.Token);
            CheckExample(result);
            Console.WriteLine($"PASS Windows process loopback to reference in {Stopwatch.GetElapsedTime(speech.SpeechEnded).TotalSeconds:0.00}s: {result}");
        }
        finally
        {
            await cancellation.CancelAsync();
            try { await capture; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            Require(recorder.CaptureState == CaptureState.Stopped, "Capture continued after cancellation.");
        }
    }

    private static void Require(bool passed, string message)
    {
        if (!passed)
            throw new InvalidOperationException(message);
    }

    private sealed class TestClock : TimeProvider
    {
        public long Ticks { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Ticks;
    }
}
