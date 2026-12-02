using System.Buffers.Binary;
using System.Diagnostics;

namespace RulesDesk;

internal sealed record SpeechSegment(float[] Samples, long SpeechEnded, long ReadyAt);

// One instance per source. Its caller serializes writes and idle checks.
internal sealed class SpeechSegmenter(int sampleRate, int channels, Action<SpeechSegment> onSpeech,
    Action<long>? onActivity = null)
{
    public const int OutputRate = 16000;
    private const int FrameSize = OutputRate / 50;
    private const int PreRollFrames = 8;
    private static readonly TimeSpan EndSilence = TimeSpan.FromMilliseconds(440);
    private readonly float[] frame = new float[FrameSize];
    private readonly Queue<float[]> preRoll = new(PreRollFrames);
    private readonly List<float> speech = new(OutputRate * 9);
    private int frameOffset, phase, averagedSamples, voicedFrames, quietFrames;
    private float sampleSum;
    private long lastVoice;

    public void Write(ReadOnlySpan<byte> pcm, long timestamp)
    {
        int blockAlign = channels * sizeof(short);
        for (int offset = 0; offset + blockAlign <= pcm.Length; offset += blockAlign)
        {
            int sum = 0;
            for (int channel = 0; channel < channels; channel++)
                sum += BinaryPrimitives.ReadInt16LittleEndian(pcm[(offset + channel * 2)..]);

            sampleSum += sum / (32768f * channels);
            averagedSamples++;
            phase += OutputRate;
            if (phase < sampleRate)
                continue;

            frame[frameOffset++] = sampleSum / averagedSamples;
            sampleSum = 0;
            averagedSamples = 0;
            phase -= sampleRate;
            if (frameOffset == FrameSize)
            {
                ProcessFrame(timestamp);
                frameOffset = 0;
            }
        }
    }

    public void FlushIfIdle(long timestamp)
    {
        // Process loopback can stop delivering packets altogether at the end of speech.
        if (speech.Count > 0 && Stopwatch.GetElapsedTime(lastVoice, timestamp) >= EndSilence)
            Complete(timestamp);
    }

    private void ProcessFrame(long timestamp)
    {
        float power = 0;
        foreach (float sample in frame)
            power += sample * sample;
        bool voiced = power / FrameSize >= 0.009f * 0.009f;

        if (speech.Count == 0 && !voiced)
        {
            if (preRoll.Count == PreRollFrames)
                preRoll.Dequeue();
            preRoll.Enqueue((float[])frame.Clone());
            return;
        }

        while (preRoll.TryDequeue(out float[]? earlier))
            speech.AddRange(earlier);
        speech.AddRange(frame);

        if (voiced)
        {
            onActivity?.Invoke(timestamp);
            lastVoice = timestamp;
            voicedFrames++;
            quietFrames = 0;
        }
        else
        {
            quietFrames++;
        }

        if (quietFrames * 20 >= EndSilence.TotalMilliseconds || speech.Count >= OutputRate * 9)
            Complete(timestamp);
    }

    private void Complete(long timestamp)
    {
        if (voicedFrames >= 6)
        {
            // Keep a little trailing silence for Whisper's final word.
            int trim = Math.Max(0, quietFrames - 6) * FrameSize;
            onSpeech(new SpeechSegment(speech.GetRange(0, speech.Count - trim).ToArray(), lastVoice, timestamp));
        }
        speech.Clear();
        voicedFrames = 0;
        quietFrames = 0;
    }
}
