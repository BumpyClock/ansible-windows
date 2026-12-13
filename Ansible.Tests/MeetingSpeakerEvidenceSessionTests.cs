using System.Text.Json;
using System.Threading.Channels;
using Ansible.Core;

namespace Ansible.Tests;

public sealed class MeetingSpeakerEvidenceSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Ansible-meeting-evidence-session-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task TeamsTitleImportPreservesUserTitleAndDoesNotRenameFinishedMeetings()
    {
        await using var session = Create(new Engine(), new());
        await session.StartAsync(new());
        await session.AdoptTeamsTitleAsync("Design review");
        Assert.Equal("Design review", session.Document!.Title);
        await session.RenameAsync("My notes");
        await session.AdoptTeamsTitleAsync("Another Teams title");
        Assert.Equal("My notes", session.Document.Title);
        await session.RenameAsync("New meeting");
        await session.EndAsync();
        await session.AdoptTeamsTitleAsync("Late observation");
        Assert.Equal("New meeting", session.Document.Title);
    }

    [Fact]
    public async Task ConfirmedTeamsCallEndDrainsSpeechAndCompletesTheNormalMeetingLifecycle()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        await using var session = Create(engine, captures);
        await session.StartAsync(new());
        await SendAsync(captures.Captures[0], engine, 2, 2);
        engine.ReportTimed([Turn(0, 2, "Last spoken words")]);
        var ends = 0;
        await MeetingContextMonitor.FollowAsync(new EndedCall(), new(42, DateTime.UtcNow),
            new(MeetingCallPresence.Active, "Design review"), session.AdoptTeamsTitleAsync,
            async () => { ends++; await session.EndAsync(); }, _ => { }, default).WaitAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(1, ends);
        Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
        Assert.Equal(MeetingStatus.Completed, session.Document!.Status);
        Assert.Equal("Design review", session.Document.Title);
        Assert.Equal("Last spoken words", Assert.Single(session.Document.Turns).Text);
        Assert.True(captures.Captures[0].IsReleased);
        Assert.False(session.IsActive);
    }

    private sealed class EndedCall : IMeetingContextReader
    {
        public Task<MeetingContextObservation> ReadAsync(MeetingDetectionCandidate identity, CancellationToken cancellationToken)
            => Task.FromResult(new MeetingContextObservation(MeetingCallPresence.Absent));
    }

    [Fact]
    public async Task TimingRefinementUsesStreamCoordinatesAfterAudioRingRollsOver()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        var aligner = new FakeWordAligner
        {
            Align = turns => turns.Select(turn => turn with
            {
                StartSeconds = turn.StartSeconds + 1,
                EndSeconds = turn.StartSeconds + 3,
                TimingQuality = MeetingTimingQuality.Aligned
            }).ToArray()
        };
        await using var session = Create(engine, captures, aligner: aligner);
        await session.StartAsync(new());
        await SendAsync(captures.Captures[0], engine, 20, 20);
        var first = Turn(0, 20, "First") with { TimingQuality = MeetingTimingQuality.Chunk };
        var recent = Turn(20, 25, "Recent") with { SpeakerId = "Speaker 1", TimingQuality = MeetingTimingQuality.Chunk };
        var pending = Turn(25, 45, "Pending") with { SpeakerId = "Speaker 2", TimingQuality = MeetingTimingQuality.Chunk };
        engine.ReportTimed([first with { IsProvisional = true }]);
        await SendAsync(captures.Captures[0], engine, 5, 25);
        engine.ReportTimed([first, recent with { IsProvisional = true }]);
        Assert.Equal(1, session.Document!.Turns[0].StartSeconds);
        await SendAsync(captures.Captures[0], engine, 20, 45);
        engine.ReportTimed([first, recent, pending with { IsProvisional = true }]);

        var candidate = Assert.Single(aligner.Inputs[1]);
        Assert.Equal("Recent", candidate.Text);
        Assert.Equal(5, candidate.StartSeconds);
        Assert.Equal(10, candidate.EndSeconds);
        Assert.Equal(30 * 16000, aligner.SampleCounts[1]);
        var refined = session.Document.Turns[1];
        Assert.Equal(21, refined.StartSeconds);
        Assert.Equal(23, refined.EndSeconds);
        Assert.Equal(MeetingTimingQuality.Aligned, refined.TimingQuality);
        Assert.Equal(1, session.Document.Turns[0].StartSeconds);
        await session.EndAsync();
    }

    [Fact]
    public async Task TimedPlaybackChunksRefineWithoutUsingPlaybackAudioForMicrophoneTurns()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        var aligner = new FakeWordAligner
        {
            Align = turns => turns.Select(turn => turn with
            {
                StartSeconds = 1.25,
                EndSeconds = 1.75,
                TimingQuality = MeetingTimingQuality.Aligned
            }).ToArray()
        };
        await using var session = Create(engine, captures, aligner: aligner);
        await session.StartAsync(new());
        await SendAsync(captures.Captures[0], engine, 2, 2);

        engine.ReportTimed([
            new("Speaker 1", 0, 2, "Remote speech") { TimingQuality = MeetingTimingQuality.Chunk, Source = MeetingAudioSource.Playback },
            new("You", 0, 2, "Local speech") { TimingQuality = MeetingTimingQuality.Chunk, Source = MeetingAudioSource.Microphone }
        ]);

        Assert.Equal(["Remote speech"], Assert.Single(aligner.Inputs).Select(turn => turn.Text));
        var turns = session.Document!.Turns;
        Assert.Equal(MeetingTimingQuality.Chunk, turns[0].TimingQuality);
        Assert.Equal(MeetingAudioSource.Microphone, turns[0].Source);
        Assert.Equal(MeetingTimingQuality.Aligned, turns[1].TimingQuality);
        Assert.Equal(MeetingAudioSource.Playback, turns[1].Source);
        await session.EndAsync();
    }

    [Fact]
    public async Task PauseResumeJoinsObserverAndRebasesItsClockOnTheNewCapture()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        var observer = new FakeSpeakerObserver();
        var observerCreations = 0;
        await using var session = Create(engine, captures, observerFactory: () => { observerCreations++; return observer; });
        await session.StartAsync(new(42));
        await SendAsync(captures.Captures[0], engine, 2, 2);
        captures.Captures[0].ClockSamplePosition = 3 * 16000;
        Assert.Equal(3 * 16000, observer.Position!());
        captures.Captures[0].Stopping = () => Assert.False(observer.Running);
        await session.PauseAsync();
        Assert.Equal(1, observer.Stops);

        await session.ResumeAsync();
        Assert.Equal(1, observerCreations);
        Assert.Equal(2, observer.Starts);
        Assert.Equal(2 * 16000, observer.Position!());
        captures.Captures[1].ClockSamplePosition = 16000;
        Assert.Equal(3 * 16000, observer.Position!());
        captures.Captures[1].Stopping = () => Assert.False(observer.Running);
        await session.EndAsync();
        Assert.True(observer.Disposed);
    }

    [Fact]
    public async Task StopBracketsConflictingTailEvidenceBeforeFinalSpeakerRefinement()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        var observer = new FakeSpeakerObserver();
        await using var session = Create(engine, captures, observerFactory: () => observer);
        await session.StartAsync(new(42));
        await SendAsync(captures.Captures[0], engine, 9, 9);
        for (var second = 0; second <= 7; second++) observer.Report(second * 16000, "Alex");
        observer.Report(8 * 16000, "Blair");
        engine.ReportTimed([
            Turn(0, 1, "First"),
            Turn(2, 3, "Second"),
            Turn(7, 9, "Conflicting tail")
        ]);
        Assert.Equal("Alex", session.Document!.GetSpeakerName("Speaker 0"));
        captures.Captures[0].Stopping = () =>
        {
            Assert.False(observer.Running);
            captures.Captures[0].ClockSamplePosition = 100 * 16000;
        };

        await session.EndAsync();

        Assert.Empty(session.Document!.AutoSpeakerNames);
        Assert.Equal("Speaker 0", session.Document.GetSpeakerName("Speaker 0"));
        Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
    }

    [Fact]
    public async Task ObserverStopFailureDoesNotBlockPauseReleaseOrResume()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        var observer = new FakeSpeakerObserver { StopFailure = new InvalidOperationException("worker faulted") };
        await using var session = Create(engine, captures, observerFactory: () => observer);
        await session.StartAsync(new(42)).WaitAsync(TimeSpan.FromSeconds(5));
        var firstCapture = captures.Captures[0];
        await SendAsync(firstCapture, engine, 1, 1);

        await session.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(MeetingSessionPhase.Paused, session.State.Phase);
        Assert.True(firstCapture.IsReleased);
        observer.StopFailure = null;
        await session.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MeetingSessionPhase.Recording, session.State.Phase);
        Assert.Equal(2, observer.Starts);
        await session.EndAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
    }

    [Fact]
    public async Task ObserverFailureAtResumeFailsTheMeetingAndReleasesTheNewCapture()
    {
        var engine = new Engine();
        var captures = new FakeMeetingCaptureFactory();
        var observer = new FakeSpeakerObserver();
        var releases = 0;
        await using var session = Create(engine, captures, observerFactory: () => observer,
            release: () => { releases++; return Task.CompletedTask; });
        await session.StartAsync(new(42)).WaitAsync(TimeSpan.FromSeconds(5));
        await SendAsync(captures.Captures[0], engine, 1, 1);
        await session.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        observer.StartFailure = new IOException("observer lost");

        var error = await Assert.ThrowsAsync<IOException>(() => session.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal("observer lost", error.Message);
        Assert.Equal(MeetingSessionPhase.Failed, session.State.Phase);
        Assert.Equal("observer lost", session.State.Error);
        Assert.Equal(MeetingStatus.Failed, session.Document!.Status);
        Assert.Equal(2, captures.Captures.Count);
        Assert.True(captures.Captures[1].IsReleased);
        Assert.False(session.IsActive);
        Assert.Equal(1, releases);
    }

    [Fact]
    public async Task CaptureFactoryFailureAtResumeLeavesThePausedMeetingRetryable()
    {
        var engine = new Engine();
        var creates = 0;
        var captures = new FakeMeetingCaptureFactory
        {
            Create = () =>
            {
                if (++creates == 2) throw new IOException("endpoint busy");
                return new();
            }
        };
        var releases = 0;
        await using var session = Create(engine, captures, release: () => { releases++; return Task.CompletedTask; });
        await session.StartAsync(new(42)).WaitAsync(TimeSpan.FromSeconds(5));
        await session.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<IOException>(() => session.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(MeetingSessionPhase.Paused, session.State.Phase);
        Assert.True(session.IsActive);
        Assert.Equal(0, releases);
        await session.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MeetingSessionPhase.Recording, session.State.Phase);
        await session.EndAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
        Assert.Equal(1, releases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EvidenceAvailabilityIsLoggedAsMeetingDiagnostics(bool observerStartFails)
    {
        var observer = new FakeSpeakerObserver
        {
            StartFailure = observerStartFails ? new InvalidOperationException("Teams not observable") : null
        };
        await using var log = new LocalDiagnosticLog(_directory);
        log.SetEnabled(true);
        await using var session = Create(new Engine(), new(), observerFactory: () => observer, diagnostics: log);
        await session.StartAsync(new(42)).WaitAsync(TimeSpan.FromSeconds(5));
        await session.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await session.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await session.EndAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
        await log.DisposeAsync();

        var entries = new List<JsonElement>();
        foreach (var line in await File.ReadAllLinesAsync(Path.Combine(log.DirectoryPath, "local-diagnostics.jsonl")))
        {
            using var json = JsonDocument.Parse(line);
            if (json.RootElement.GetProperty("Family").GetString() == "Meeting")
                entries.Add(json.RootElement.Clone());
        }
        var refinement = Assert.Single(entries, entry => entry.GetProperty("Kind").GetString() == "RefinementAvailability");
        Assert.False(refinement.GetProperty("Available").GetBoolean());
        var naming = entries.Where(entry => entry.GetProperty("Kind").GetString() == "NamingAvailability").ToArray();
        Assert.Equal(2, naming.Length);
        Assert.All(naming, entry => Assert.Equal(!observerStartFails, entry.GetProperty("Available").GetBoolean()));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static MeetingTurn Turn(double start, double end, string text) =>
        new("Speaker 0", start, end, text) { TimingQuality = MeetingTimingQuality.Aligned, Source = MeetingAudioSource.Playback };

    private static MeetingSession Create(Engine engine, FakeMeetingCaptureFactory captures,
        Func<FakeSpeakerObserver>? observerFactory = null, FakeWordAligner? aligner = null,
        LocalDiagnosticLog? diagnostics = null, Func<Task>? release = null) =>
        new(() => engine, captures, new(Path.GetTempPath()), () => new(), release: release,
            observerFactory: observerFactory, alignerFactory: aligner is null ? null : () => aligner,
            writeMeeting: _ => Task.CompletedTask, diagnostics: diagnostics);

    private static async Task SendAsync(FakeMeetingCapture capture, Engine engine, int seconds, int totalSeconds)
    {
        capture.Send(seconds * 32000);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (engine.Samples != totalSeconds * 16000) await Task.Delay(5, timeout.Token);
    }

    private sealed class Engine : IMeetingRecognitionEngine
    {
        private IProgress<TranscriptUpdate>? _progress;
        private IReadOnlyList<MeetingTurn> _turns = [];
        private long _samples;
        public long Samples => Interlocked.Read(ref _samples);
        public Task<IReadOnlyList<AudioModel>> ConnectAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AudioModel>>([new() { Id = "vibevoice", Family = "vibevoice_asr_streaming", Mode = "streaming" }]);
        public Task PrepareMeetingAsync(AudioModel model, RecognitionOptions options, CancellationToken token) => Task.CompletedTask;
        public async Task StreamMeetingAsync(AudioModel model, ChannelReader<MeetingAudioPacket> audio, RecognitionOptions options,
            IProgress<TranscriptUpdate> progress, CancellationToken token, Action? onReady = null)
        {
            _progress = progress;
            onReady?.Invoke();
            await foreach (var packet in audio.ReadAllAsync(token)) Interlocked.Add(ref _samples, packet.Samples);
            progress.Report(new("", true)
            {
                SpeakerTurns = _turns.Select(turn => turn with { IsProvisional = false }).ToArray()
            });
        }
        public void ReportTimed(IReadOnlyList<MeetingTurn> turns)
        {
            _turns = turns;
            _progress!.Report(new("", false) { SpeakerTurns = turns });
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
