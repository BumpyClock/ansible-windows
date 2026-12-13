using System.Collections.Concurrent;
using System.Threading.Channels;
using Ansible.Core;

namespace Ansible.Tests;

public sealed class NativeMeetingSourceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownFinalSourceSpeechFailsInsteadOfPublishingEmptySpeech(bool playback)
    {
        var result = NativeTranscript.Normalize("vibevoice_asr_streaming", "Unparseable annotated result", [], []);
        Assert.Null(result.SpeechText);
        var update = new TranscriptUpdate(result.DisplayText, true, result.SpeechText);
        Assert.Throws<InvalidDataException>(() => playback
            ? NativeAudioEngine.ToPlaybackUpdate(update, new MeetingTranscript())
            : NativeAudioEngine.ToMicrophoneUpdate(update, new CumulativeMeetingChunks()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KnownEmptyFinalSourceSpeechRemainsEmpty(bool playback)
    {
        var update = new TranscriptUpdate("", true, "");
        var converted = playback
            ? NativeAudioEngine.ToPlaybackUpdate(update, new MeetingTranscript())
            : NativeAudioEngine.ToMicrophoneUpdate(update, new CumulativeMeetingChunks());
        Assert.Equal("", converted.SpeechText);
        Assert.Empty(converted.SpeakerTurns!);
    }

    [Theory]
    [InlineData(0, 0, 1600)]
    [InlineData(0, 0.000001, 1600)]
    [InlineData(3200, 0, 3200)]
    [InlineData(3200, 0.5, 8000)]
    [InlineData(480000, 30, 480000)]
    public void StreamingCadenceUsesNativePreferenceOrDefault(long frames, double seconds, int expected)
        => Assert.Equal(expected, NativeAudioEngine.StreamingPacketFrames(frames, seconds));

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(480001, 0)]
    [InlineData(0, 30.01)]
    [InlineData(0, double.NaN)]
    [InlineData(0, double.PositiveInfinity)]
    public void InvalidStreamingCadenceFailsBeforeConversion(long frames, double seconds)
        => Assert.Throws<InvalidDataException>(() => NativeAudioEngine.StreamingPacketFrames(frames, seconds));

    private const string VibeVoice = "vibevoice-streaming-1.5b-q4";

    [SpeakerModelFact(AudioModelDefaults.RecognitionModelId), Trait("Category", "NativeIntegration")]
    public Task NemotronMicrophoneWithSilentPlayback() => VerifySourcesAsync(AudioModelDefaults.RecognitionModelId, false);

    [SpeakerModelFact(AudioModelDefaults.RecognitionModelId), Trait("Category", "NativeIntegration")]
    public Task NemotronSimultaneousChannels() => VerifySourcesAsync(AudioModelDefaults.RecognitionModelId, true);

    [SpeakerModelFact(AudioModelDefaults.KrokoModelId), Trait("Category", "NativeIntegration")]
    public Task KrokoMicrophoneWithSilentPlayback() => VerifySourcesAsync(AudioModelDefaults.KrokoModelId, false);

    [SpeakerModelFact(AudioModelDefaults.KrokoModelId), Trait("Category", "NativeIntegration")]
    public Task KrokoSimultaneousChannels() => VerifySourcesAsync(AudioModelDefaults.KrokoModelId, true);

    [SpeakerModelFact(VibeVoice), Trait("Category", "NativeIntegration")]
    public Task VibeVoiceMicrophoneWithSilentPlayback() => VerifySourcesAsync(VibeVoice, false);

    [SpeakerModelFact(VibeVoice), Trait("Category", "NativeIntegration")]
    public Task VibeVoiceSimultaneousChannels() => VerifySourcesAsync(VibeVoice, true);

    private static async Task VerifySourcesAsync(string modelId, bool includePlayback)
    {
        var paths = NativeTestPaths.Current();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var engine = new NativeAudioEngine(paths.Library, paths.Catalog, paths.Models);
        var model = Assert.Single(await engine.ConnectAsync(timeout.Token), candidate => candidate.Id == modelId);
        var pcm = await new AudioInputReader().ReadReplayAsync(paths.Sample, timeout.Token);
        var audio = Channel.CreateBounded<MeetingAudioPacket>(2);
        var updates = new ConcurrentQueue<TranscriptUpdate>();
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new ProgressSink(update =>
        {
            updates.Enqueue(update);
            if (!update.IsFinal && update.SpeakerTurns?.Any(turn => turn.Source == MeetingAudioSource.Microphone &&
                !string.IsNullOrWhiteSpace(turn.Text)) == true)
                live.TrySetResult();
        });
        var options = new RecognitionOptions(Backend: NativeBackend.Cpu);
        await engine.PrepareMeetingAsync(model, options, timeout.Token);
        var recognition = engine.StreamMeetingAsync(model, audio.Reader, options, progress, timeout.Token);
        try
        {
            await audio.Writer.WriteAsync(new(pcm, includePlayback ? pcm : new byte[pcm.Length]), timeout.Token);
            var first = await Task.WhenAny(live.Task, recognition).WaitAsync(timeout.Token);
            if (first == recognition) await recognition;
            Assert.Same(live.Task, first);
            Assert.False(recognition.IsCompleted);
        }
        finally
        {
            audio.Writer.TryComplete();
            await recognition;
        }

        var final = Assert.Single(updates, update => update.IsFinal);
        Assert.Equal(pcm.Length / 2L, final.ProcessedSamples);
        var finalTurns = Assert.IsAssignableFrom<IReadOnlyList<MeetingTurn>>(final.SpeakerTurns);
        var local = finalTurns.Where(turn => turn.Source == MeetingAudioSource.Microphone).ToArray();
        Assert.NotEmpty(local);
        Assert.All(local, turn => Assert.Equal("You", turn.SpeakerId));
        Assert.Contains("mother nature", string.Join(" ", local.Select(turn => turn.Text)), StringComparison.OrdinalIgnoreCase);
        var remote = finalTurns.Where(turn => turn.Source == MeetingAudioSource.Playback).ToArray();
        if (includePlayback)
        {
            Assert.NotEmpty(remote);
            Assert.Contains("mother nature", string.Join(" ", remote.Select(turn => turn.Text)), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(remote, turn => turn.SpeakerId.StartsWith("Speaker ", StringComparison.Ordinal));
        }
        else Assert.Empty(remote);
        Assert.DoesNotContain(finalTurns, turn => turn.Source == MeetingAudioSource.Mixed);
        Assert.All(finalTurns, turn => Assert.False(turn.IsProvisional));
    }

    private sealed class ProgressSink(Action<TranscriptUpdate> report) : IProgress<TranscriptUpdate>
    {
        public void Report(TranscriptUpdate update) => report(update);
    }
}
