using System.Diagnostics;
using Ansible.Core;
using Xunit.Abstractions;

namespace Ansible.Tests;

public sealed class NativeMeetingPipelineTests(ITestOutputHelper output)
{
    [Fact, Trait("Category", "NativeIntegration")]
    public async Task PublicSampleStreamsBeforeEndAndFinalizesWithCpuAlignment()
    {
        var paths = NativeTestPaths.Current();
        var storeDirectory = Path.Combine(Path.GetTempPath(), "Ansible-native-meeting-" + Guid.NewGuid().ToString("N"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var pcm = await new AudioInputReader().ReadReplayAsync(paths.Sample, timeout.Token);
        var capture = new FakeMeetingCapture();
        capture.Send(pcm);
        var captures = new FakeMeetingCaptureFactory { Create = () => capture };
        var firstSpeech = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = Stopwatch.StartNew();
        var session = new MeetingSession(
            () => new NativeAudioEngine(paths.Library, paths.Catalog, paths.Models, threads: 4), captures,
            new MeetingStore(storeDirectory), () => new RecognitionOptions(Backend: NativeBackend.Cpu),
            alignerFactory: () => new NativeMeetingWordAligner(paths.Library, paths.Catalog, paths.Models, threads: 4),
            getModelId: () => "vibevoice-streaming-1.5b-q4");
        session.StateChanged += state =>
        {
            if (state.Document?.Turns.Any(turn => !string.IsNullOrWhiteSpace(turn.Text)) == true)
                firstSpeech.TrySetResult();
            if (state.Phase == MeetingSessionPhase.Failed)
                firstSpeech.TrySetException(new InvalidOperationException(state.Error ?? "Native meeting pipeline failed."));
        };
        try
        {
            await session.StartAsync(new()).WaitAsync(timeout.Token);
            await firstSpeech.Task.WaitAsync(timeout.Token);
            Assert.True(session.IsActive);
            Assert.False(capture.IsReleased);
            Assert.False(capture.Audio.Completion.IsCompleted);
            Assert.Equal(MeetingSessionPhase.Recording, session.State.Phase);
            Assert.Null(session.State.Error);
            output.WriteLine($"Measured: first public-sample speech through combined pipeline {timer.Elapsed.TotalSeconds:F2}s; aligned turns {session.Document!.Turns.Count(turn => turn.TimingQuality == MeetingTimingQuality.Aligned)}.");

            await session.EndAsync().WaitAsync(timeout.Token);
            Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
            Assert.Null(session.State.Error);
            Assert.False(session.IsActive);
            Assert.True(capture.IsReleased);
            var document = await new MeetingStore(storeDirectory).LoadAsync(session.Document!.Id, timeout.Token);
            Assert.Equal(MeetingStatus.Completed, document.Status);
            Assert.NotEmpty(document.Turns);
            Assert.All(document.Turns, turn => Assert.False(turn.IsProvisional));
            if (!document.Turns.Any(turn => turn.TimingQuality == MeetingTimingQuality.Aligned))
                foreach (var turn in document.Turns)
                {
                    var words = turn.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    output.WriteLine($"Public sample boundary diagnostic ({words.Length} words): {string.Join(' ', words.Take(8))} … {string.Join(' ', words.TakeLast(8))}");
                }
            Assert.Contains(document.Turns, turn => turn.TimingQuality == MeetingTimingQuality.Aligned);
            Assert.Single(Directory.GetFiles(storeDirectory));
            Assert.EndsWith(".json", Directory.GetFiles(storeDirectory)[0]);
            output.WriteLine($"Measured: combined pipeline finalized {timer.Elapsed.TotalSeconds:F2}s; final aligned turns {document.Turns.Count(turn => turn.TimingQuality == MeetingTimingQuality.Aligned)}; working set {Process.GetCurrentProcess().WorkingSet64 / 1048576.0:F1}MiB.");
        }
        finally
        {
            await session.DisposeAsync();
            if (Directory.Exists(storeDirectory))
            {
                var temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
                Assert.StartsWith(temporaryRoot, Path.GetFullPath(storeDirectory), StringComparison.OrdinalIgnoreCase);
                Directory.Delete(storeDirectory, recursive: true);
            }
        }
    }
}
