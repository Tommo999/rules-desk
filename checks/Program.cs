using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Media;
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

        if (args is ["bridge-fixture"])
        {
            Task.Run(FoundryChecks.RunFixtureAsync).GetAwaiter().GetResult();
            return;
        }

        CheckReferenceSearch();
        CheckImportedReferences();
        CheckSegmentation();
        CheckWindow();

        if (args is ["bridge"])
            Task.Run(FoundryChecks.RunAsync).GetAwaiter().GetResult();
        else if (args is [string model, string wave])
            Task.Run(() => CheckSpeechAsync(model, wave)).GetAwaiter().GetResult();
        else if (args is ["loopback", string loopbackModel, string loopbackWave])
            Task.Run(() => CheckLoopbackAsync(loopbackModel, loopbackWave, 1)).GetAwaiter().GetResult();
        else if (args is ["loopback", string sampleModel, string sampleWave, string count]
            && int.TryParse(count, out int trials) && trials is >= 1 and <= 20)
            Task.Run(() => CheckLoopbackAsync(sampleModel, sampleWave, trials)).GetAwaiter().GetResult();
        else if (args is ["pdf", string pdf, string serverPort, string unusedPort]
            && int.TryParse(serverPort, out int port) && int.TryParse(unusedPort, out int closedPort))
            Task.Run(() => CheckPdfAsync(pdf, port, closedPort)).GetAwaiter().GetResult();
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
        Require(Index.Find("Does getting back up trigger Reactive Strike?", true)
            .Single(match => match.Reference.Title == "Stand").Phrase == "getting back up",
            "The match should retain the specific alias.");

        var clock = new TestClock();
        var recent = new RecentSuggestions(clock);
        Uri stand = Index.Search("stand").Single().Url;
        Require(recent.ShouldShow(stand) && !recent.ShouldShow(stand), "Repeat should be suppressed.");
        clock.Ticks += 29;
        Require(!recent.ShouldShow(stand), "Repeat was shown too soon.");
        clock.Ticks++;
        Require(recent.ShouldShow(stand), "Repeat should be allowed after 30 seconds.");
        recent.Dismiss(stand);
        clock.Ticks += 60;
        Require(!recent.ShouldShow(stand) && !Index.Find("Can I stand?", true, recent.CanSuggest)
            .Any(match => match.Reference.Url == stand), "Dismissal should outlast the normal cooldown.");
        Require(Index.Search("stand").Single().Url == stand, "Dismissal must leave manual search available.");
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
        string path = Path.Combine(Path.GetTempPath(), $"RulesDesk-check-{Guid.NewGuid():N}.json");
        string aliasPath = $"{path}.aliases";
        try
        {
            var stand = Index.Search("stand").Single();
            var figment = new RuleReference("Figment", "Archives of Nethys · Player Core",
                new Uri("https://2e.aonprd.com/Spells.aspx?ID=1528"), "Creates a small illusion.",
                ["brief illusion"]);
            var importedStand = stand with { Reason = "A generated description.", Aliases = ["rise to your feet"] };
            Require(RuleReferenceStore.Install([figment, importedStand], path) == 2,
                "Both selected references should be installed.");
            using (RuleReferenceStore.OpenWriteLock(path))
            {
                bool rejected = false;
                try { RuleReferenceStore.Install([figment with { Aliases = ["concurrent write"] }], path); }
                catch (IOException) { rejected = true; }
                Require(rejected, "A competing install should leave the existing library untouched.");
            }
            var withImports = new ReferenceIndex(path, aliasPath);
            Require(withImports.Search("Can I cast a brief illusion?", true).Single().Title == "Figment",
                "Imported aliases must work in live search.");
            Require(withImports.Search("rise to your feet").Single().Reason == importedStand.Reason,
                "A link-only starter must retain the imported summary for the same URL.");
            AliasOverrides.Update(aliasPath, stand.Url, AliasText.Parse("stand from floor\nStand From Floor\n "));
            var edited = new ReferenceIndex(path, aliasPath);
            Require(edited.Search("stand from floor").Single().Url == stand.Url
                && edited.Search("getting back up").Count == 0 && edited.Search("stand").Count == 1,
                "Alias overrides should persist, replace prior aliases, and retain title search.");
            AliasOverrides.Update(aliasPath, stand.Url, null);
            Require(new ReferenceIndex(path, aliasPath).Search("rise to your feet").Single().Url == stand.Url,
                "Reset should restore bundled and imported aliases.");

            File.WriteAllText(path, "null");
            var invalid = new ReferenceIndex(path);
            Require(invalid.ImportError is not null && invalid.Search("stand").Single().Title == "Stand",
                "A broken user index must leave the bundled index available.");
            Console.WriteLine("PASS imported references, alias merging and invalid-file fallback");
        }
        finally
        {
            foreach (string file in new[] { path, $"{path}.lock", aliasPath, $"{aliasPath}.lock" })
                File.Delete(file);
        }
    }

    private static void CheckSegmentation()
    {
        var captured = new List<SpeechSegment>();
        var activity = new AudioActivity();
        var segmenter = new SpeechSegmenter(44100, 2, captured.Add, timestamp => activity.Pulse(AudioSource.Mic, timestamp));
        byte[] frame = new byte[882 * 4];
        long now = Stopwatch.GetTimestamp();
        segmenter.Write(frame, now);
        for (int offset = 0; offset < frame.Length; offset += 2)
            BinaryPrimitives.WriteInt16LittleEndian(frame.AsSpan(offset), 2500);
        for (int i = 0; i < 10; i++)
            segmenter.Write(frame, now);
        Require(activity.IsActive(AudioSource.Mic, now) && !activity.IsActive(AudioSource.Discord, now)
            && !activity.IsActive(AudioSource.Mic, now + Stopwatch.Frequency), "Activity should expire independently by source.");
        segmenter.FlushIfIdle(now + Stopwatch.Frequency / 4);
        Require(captured.Count == 0, "Speech flushed too early.");
        segmenter.FlushIfIdle(now + Stopwatch.Frequency / 2);
        Require(captured.Count == 1 && captured[0].Samples.Length == 11 * 320, "Speech boundary or resampling mismatch.");
        segmenter.FlushIfIdle(now + Stopwatch.Frequency);
        Require(captured.Count == 1, "An idle stream should not replay the last segment.");
        Require(SessionTiming.Median([2, 4, 6, 8]) == 5 && SessionTiming.Percentile90([2, 4, 6, 8]) == 8,
            "Timing summary must report the median and nearest-rank P90.");
        Console.WriteLine("PASS stereo resampling and idle speech segmentation");
    }

    private static void CheckWindow()
    {
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow();
        window.Measure(new Size(454, 765));
        Require(window.FindName("ListenButton") is not null && window.FindName("Query") is not null,
            "Window failed to load its listening and search controls.");
        window.Close();
        Console.WriteLine("PASS WPF window loads");
    }

    private static async Task CheckPdfAsync(string pdf, int port, int closedPort)
    {
        var options = new PdfScanOptions(null, ModelServer.Presets[0].Connect(portOverride: port), "7", "Player Core");
        var result = await PdfImportService.ScanAsync(pdf, options, null, CancellationToken.None);
        Require(result.PagesCompleted == 1 && result.Topics.Any(topic => topic is
                { Title: "Figment", Match.Url.AbsoluteUri: "https://2e.aonprd.com/Spells.aspx?ID=1528" })
            && result.Topics.Any(topic => topic is { Title: "Figment", Category: "condition", Match: null }),
            "The shared PDF service should return an exact match and an unresolved review row.");
        var stand = new NethysCandidate("Stand", "Player Core", "action",
            new Uri("https://2e.aonprd.com/Actions.aspx?ID=2303"), Remaster: true);
        var ambiguous = NethysSearch.Choose([stand, stand with { Url = new Uri("https://2e.aonprd.com/Actions.aspx?ID=82") }],
            "action", "Player Core");
        Require(ambiguous.Selected is null && ambiguous.Candidates.Length == 2,
            "An ambiguous search must return candidates for review.");

        using var cancellation = new CancellationTokenSource();
        bool cancelled = false;
        try
        {
            await PdfImportService.ScanAsync(pdf, options, new CallbackProgress(_ => cancellation.Cancel()), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { cancelled = true; }
        Require(cancelled, "Cancelling a scan should stop collection before install.");

        bool failed = false;
        try { await PdfImportService.ScanAsync(pdf, options with { Endpoint = ModelServer.Presets[0].Connect(portOverride: closedPort) }, null, CancellationToken.None); }
        catch (InvalidOperationException error) when (error.Message.StartsWith("The model server", StringComparison.Ordinal))
        {
            failed = true;
        }
        Require(failed, "An unavailable LM Studio instance should be reported to the caller.");
        Console.WriteLine("PASS shared PDF scan, link review, cancellation and failed connection");
    }

    private sealed class CallbackProgress(Action<string> callback) : IProgress<string>
    {
        public void Report(string message) => callback(message);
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

    private static async Task CheckLoopbackAsync(string model, string wave, int trials)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            throw new PlatformNotSupportedException("Use Windows 11 for the loopback check.");
        using var factory = LocalSpeech.OpenModel(model);
        await using var processor = LocalSpeech.CreateProcessor(factory);
        var results = new List<double>();
        for (int i = 0; i < trials; i++)
            results.Add(await MeasureLoopbackAsync(processor, wave, checkIsolation: i == 0));
        Console.WriteLine($"Controlled process loopback: {trials} samples · median {SessionTiming.Median(results):0.00}s · P90 {SessionTiming.Percentile90(results):0.00}s");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.22000")]
    private static async Task<double> MeasureLoopbackAsync(Whisper.net.WhisperProcessor processor, string wave,
        bool checkIsolation)
    {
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
            if (checkIsolation)
            {
                using var playback = new SoundPlayer(wave);
                await Task.Run(playback.PlaySync, cancellation.Token);
                await Task.Delay(650, cancellation.Token);
                Require(!segment.Task.IsCompleted, "Audio from outside the target process was captured.");
                Console.WriteLine("PASS process loopback excluded another app's playback");
            }
            ready.Set();
            if (await Task.WhenAny(segment.Task, capture) == capture)
                await capture;
            var speech = await segment.Task.WaitAsync(cancellation.Token);
            string result = await LocalSpeech.TranscribeAsync(processor, speech.Samples, cancellation.Token);
            CheckExample(result);
            double elapsed = Stopwatch.GetElapsedTime(speech.SpeechEnded).TotalSeconds;
            Console.WriteLine($"PASS Windows process loopback to reference in {elapsed:0.00}s: {result}");
            return elapsed;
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
