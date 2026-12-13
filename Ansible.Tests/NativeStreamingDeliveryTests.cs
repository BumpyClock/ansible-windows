using System.Threading.Channels;
using Ansible.Core;

namespace Ansible.Tests;

public sealed class NativeStreamingDeliveryTests
{
    [Fact]
    [Trait("Category", "NativeIntegration")]
    public async Task NemotronEmitsAuthoritativeSpeechWhileAudioInputIsStillOpen()
    {
        var paths = NativeTestPaths.Current();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var engine = new NativeAudioEngine(paths.Library, paths.Catalog, paths.Models, threads: 2);
        var models = await engine.ConnectAsync(timeout.Token);
        var model = Assert.Single(models, candidate => candidate.Id == "nemotron-asr-0.6b-q8");
        Assert.True(model.CanInsertDictation);
        var audio = Channel.CreateUnbounded<byte[]>();
        var firstSpeech = new TaskCompletionSource<TranscriptUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new InlineProgress(update =>
        {
            if (!update.IsFinal && !string.IsNullOrWhiteSpace(update.SpeechText))
            {
                firstSpeech.TrySetResult(update);
            }
        });
        var recognition = engine.StreamAsync(model, audio.Reader, new(Backend: NativeBackend.Cpu), progress, timeout.Token);
        RecognitionResult final;
        try
        {
            var pcm = await new AudioInputReader().ReadReplayAsync(paths.Sample, timeout.Token);
            await audio.Writer.WriteAsync(pcm, timeout.Token);
            var update = await firstSpeech.Task.WaitAsync(timeout.Token);
            Assert.False(recognition.IsCompleted);
            Assert.False(update.IsFinal);
            Assert.False(string.IsNullOrWhiteSpace(update.SpeechText));

        }
        finally
        {
            audio.Writer.TryComplete();
            final = await recognition;
        }

        Assert.False(string.IsNullOrWhiteSpace(final.SpeechText));
    }

    private sealed class InlineProgress(Action<TranscriptUpdate> report) : IProgress<TranscriptUpdate>
    {
        public void Report(TranscriptUpdate value) => report(value);
    }
}
