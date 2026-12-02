using System.Diagnostics;

namespace RulesDesk;

internal sealed class AudioActivity
{
    private readonly long[] lastSignal = new long[2];
    public void Pulse(AudioSource source, long timestamp) =>
        Interlocked.Exchange(ref lastSignal[(int)source], timestamp);
    public bool IsActive(AudioSource source, long now)
    {
        long signal = Interlocked.Read(ref lastSignal[(int)source]);
        return signal != 0 && Stopwatch.GetElapsedTime(signal, now) < TimeSpan.FromMilliseconds(350);
    }
    public void Clear(AudioSource source) => Pulse(source, 0);
}

internal sealed record TimingSample(double Total, double Segmentation, double Queue, double Transcription)
{
    public static TimingSample From(Transcription speech, long displayed) => new(
        Stopwatch.GetElapsedTime(speech.SpeechEnded, displayed).TotalSeconds,
        Stopwatch.GetElapsedTime(speech.SpeechEnded, speech.ReadyAt).TotalSeconds,
        Stopwatch.GetElapsedTime(speech.ReadyAt, speech.TranscriptionStarted).TotalSeconds,
        Stopwatch.GetElapsedTime(speech.TranscriptionStarted, speech.TranscriptionEnded).TotalSeconds);
}

internal sealed class SessionTiming
{
    private readonly Queue<TimingSample>[] samples = [new(), new()];

    public void Add(AudioSource source, TimingSample sample)
    {
        var queue = samples[(int)source];
        queue.Enqueue(sample);
        if (queue.Count > 256)
            queue.Dequeue();
    }

    public string Describe(AudioSource source)
    {
        var queue = samples[(int)source];
        if (queue.Count == 0)
            return $"{source} · No suggestions measured";
        return $"{source} · {queue.Count} questions\n" +
            $"Total median {Median(queue.Select(sample => sample.Total)):0.00} s, P90 {Percentile90(queue.Select(sample => sample.Total)):0.00} s\n" +
            $"Median stages: segmentation {Median(queue.Select(sample => sample.Segmentation)):0.00} s, " +
            $"queue {Median(queue.Select(sample => sample.Queue)):0.00} s, " +
            $"transcription {Median(queue.Select(sample => sample.Transcription)):0.00} s";
    }

    public void Clear()
    {
        foreach (var queue in samples)
            queue.Clear();
    }

    internal static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    internal static double Percentile90(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return sorted[(int)Math.Ceiling(.9 * sorted.Length) - 1];
    }
}
