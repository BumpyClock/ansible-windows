using System.Threading.Channels;
using Ansible.Core;
using CaptureFactory = Ansible.Tests.FakeMeetingCaptureFactory;

namespace Ansible.Tests;

public sealed class DiarizedMeetingSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Ansible-diarized-" + Guid.NewGuid().ToString("N"));
    private static readonly MeetingCaptureRequest Request = new();
    private static readonly AudioModel Nemotron = new()
    {
        Id = AudioModelDefaults.RecognitionModelId, Family = "nemotron_asr", Mode = "streaming"
    };
    private static readonly AudioModel Kroko = new()
    {
        Id = AudioModelDefaults.KrokoModelId, Family = "kroko_asr", Mode = "streaming", SupportsCustomDictionary = true
    };
    private static readonly AudioModel Diarizer = new()
    {
        Id = AudioModelDefaults.DiarizationModelId, Family = "nemotron_3_diar", Task = "diar", Mode = "streaming"
    };
    private static readonly AudioModel VibeVoice = new()
    {
        Id = "vibevoice-streaming-1.5b-q4", Family = "vibevoice_asr_streaming", Mode = "streaming"
    };

    [Fact]
    public async Task DefaultMeetingPrefersPairedNemotronRegardlessOfCatalogOrder()
    {
        var engine = new Engine([VibeVoice, Kroko, Diarizer, Nemotron]);
        await using var session = Create(engine, new());
        await session.StartAsync(Request);
        Assert.Equal(Nemotron, engine.Model);
        Assert.Empty(engine.Options!.CustomDictionary);
        await session.EndAsync();
    }

    [Fact]
    public async Task DefaultMeetingKeepsVibeVoiceWhenCompanionIsNotInstalled()
    {
        var engine = new Engine([Nemotron, VibeVoice]);
        await using var session = Create(engine, new());
        await session.StartAsync(Request);
        Assert.Equal(VibeVoice, engine.Model);
        await session.EndAsync();
    }

    [Theory]
    [InlineData("kroko-en-64l-q8")]
    [InlineData("vibevoice-streaming-1.5b-q4")]
    public async Task ExplicitMeetingChoiceSelectsRequestedModel(string id)
    {
        var engine = new Engine([Nemotron, Kroko, Diarizer, VibeVoice]);
        await using var session = Create(engine, new(), () => id);
        await session.StartAsync(Request);
        Assert.Equal(id, engine.Model!.Id);
        Assert.Equal(id == Kroko.Id ? "Mother Nature" : "", engine.Options!.CustomDictionary);
        await session.EndAsync();
    }

    [Fact]
    public async Task UnconfiguredMeetingSkipsAPairThatCannotKeepRealTimeAndSaysSo()
    {
        var engine = new Engine([Nemotron, Kroko, Diarizer, VibeVoice])
        {
            PrepareFailure = model => model == Nemotron ? new MeetingRealTimeException(model.Id, NativeBackend.Cpu, 0.95, 0.5) : null
        };
        var capture = new CaptureFactory();
        await using var session = Create(engine, capture);
        await session.StartAsync(Request);
        Assert.Equal([Nemotron, Kroko], engine.Prepared);
        Assert.Equal(Kroko, engine.Model);
        Assert.Single(capture.Captures);
        Assert.Contains("0.95x real time on Cpu", session.State.SelectionNotice);
        Assert.EndsWith("Using kroko-en-64l-q8 instead.", session.State.SelectionNotice);
        Assert.Null(session.State.Error);
        await session.EndAsync();
    }

    [Fact]
    public async Task UnconfiguredMeetingFallsThroughToVibeVoiceWhenBothPairsAreTooSlow()
    {
        var engine = new Engine([Nemotron, Kroko, Diarizer, VibeVoice])
        {
            PrepareFailure = model => model != VibeVoice ? new MeetingRealTimeException(model.Id, NativeBackend.Cpu, 0.8, 0.5) : null
        };
        await using var session = Create(engine, new());
        await session.StartAsync(Request);
        Assert.Equal([Nemotron, Kroko, VibeVoice], engine.Prepared);
        Assert.Equal(VibeVoice, engine.Model);
        Assert.Contains("Using vibevoice-streaming-1.5b-q4 instead.", session.State.SelectionNotice);
        await session.EndAsync();
    }

    [Fact]
    public async Task UnconfiguredMeetingFailsWhenEveryCandidateIsTooSlow()
    {
        var engine = new Engine([Nemotron, Diarizer, VibeVoice])
        {
            PrepareFailure = model => new MeetingRealTimeException(model.Id, NativeBackend.Cpu, 0.8, 0.5)
        };
        var capture = new CaptureFactory();
        await using var session = Create(engine, capture);
        var error = await Assert.ThrowsAsync<MeetingRealTimeException>(() => session.StartAsync(Request));
        Assert.Equal(VibeVoice.Id, error.ModelId);
        Assert.Contains("Earlier candidates: nemotron-asr-0.6b-q8 measured 0.80x", error.Message);
        Assert.Equal([Nemotron, VibeVoice], engine.Prepared);
        Assert.Empty(capture.Captures);
        Assert.False(session.IsActive);
        Assert.Equal(MeetingSessionPhase.Failed, session.State.Phase);
        Assert.Equal(error.Message, session.State.Error);
    }

    [Fact]
    public async Task ExplicitChoiceThatCannotKeepRealTimeFailsInsteadOfSwitching()
    {
        var engine = new Engine([Nemotron, Kroko, Diarizer, VibeVoice])
        {
            PrepareFailure = model => new MeetingRealTimeException(model.Id, NativeBackend.Cpu, 0.95, 0.5)
        };
        var capture = new CaptureFactory();
        await using var session = Create(engine, capture, () => Nemotron.Id);
        await Assert.ThrowsAsync<MeetingRealTimeException>(() => session.StartAsync(Request));
        Assert.Equal([Nemotron], engine.Prepared);
        Assert.Empty(capture.Captures);
        Assert.False(session.IsActive);
        Assert.Null(session.State.SelectionNotice);
    }

    [Theory]
    [InlineData("nemotron-asr-0.6b-q8")]
    [InlineData("kroko-en-64l-q8")]
    public async Task ExplicitPairedChoiceWithoutTheCompanionFailsStart(string id)
    {
        var engine = new Engine([Nemotron, Kroko, VibeVoice]);
        var capture = new CaptureFactory();
        await using var session = Create(engine, capture, () => id);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync(Request));
        Assert.Contains("Nemotron 3 Diarization", error.Message);
        Assert.Empty(engine.Prepared);
        Assert.Empty(capture.Captures);
        Assert.False(session.IsActive);
    }

    [Fact]
    public async Task CompanionWithoutAPairedAsrLeavesVibeVoiceForUnconfiguredMeetings()
    {
        var engine = new Engine([Diarizer, VibeVoice]);
        await using var session = Create(engine, new());
        await session.StartAsync(Request);
        Assert.Equal(VibeVoice, engine.Model);
        Assert.Null(session.State.SelectionNotice);
        await session.EndAsync();
    }

    [Fact]
    public async Task PairPreparationFailureOtherThanPaceFailsStartWithoutSwitching()
    {
        var engine = new Engine([Nemotron, Kroko, Diarizer, VibeVoice])
        {
            PrepareFailure = model => model == Nemotron ? new InvalidOperationException("Diarizer session failed after the ASR loaded.") : null
        };
        var capture = new CaptureFactory();
        await using var session = Create(engine, capture);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync(Request));
        Assert.Equal("Diarizer session failed after the ASR loaded.", error.Message);
        Assert.Equal([Nemotron], engine.Prepared);
        Assert.Empty(capture.Captures);
        Assert.False(session.IsActive);
        Assert.Equal(MeetingSessionPhase.Failed, session.State.Phase);
    }

    [Fact]
    public async Task RecognitionFailureBeforeReadyFailsStartAndReleasesCapture()
    {
        var engine = new Engine([Nemotron, Diarizer]) { StreamFailure = new InvalidDataException("The public sample produced no speaker activity.") };
        var capture = new CaptureFactory();
        await using var session = Create(engine, capture);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync(Request));
        Assert.Equal("The public sample produced no speaker activity.", error.Message);
        Assert.True(Assert.Single(capture.Captures).IsReleased);
        Assert.False(session.IsActive);
        Assert.Equal(MeetingSessionPhase.Failed, session.State.Phase);
    }

    [Fact]
    public async Task MissingExplicitModelDoesNotOpenCaptureOrSilentlySwitch()
    {
        var capture = new CaptureFactory();
        await using var session = Create(new([Nemotron, Diarizer]), capture, () => Kroko.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync(Request));
        Assert.Empty(capture.Captures);
        Assert.False(session.IsActive);
    }

    [Fact]
    public async Task RepeatedTurnsKeepTheSavedSnapshotUntilTheTranscriptOrSpeakerEvidenceChanges()
    {
        var engine = new Engine([Nemotron, Diarizer]);
        var capture = new CaptureFactory();
        var observer = new FakeSpeakerObserver();
        var writes = Channel.CreateUnbounded<MeetingDocument>();
        await using var session = new MeetingSession(() => engine, capture, new(_directory), () => new(),
            observerFactory: () => observer, writeMeeting: document =>
            {
                if (document.Turns.Count > 0) writes.Writer.TryWrite(document);
                return Task.CompletedTask;
            });
        await session.StartAsync(new(42));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Single(capture.Captures).Send(6 * 32000);
        while (engine.ReadBytes < 6 * 32000) await Task.Delay(5, timeout.Token);

        var first = new MeetingTurn("Speaker 0", 1, 2, "First")
            { Source = MeetingAudioSource.Playback, TimingQuality = MeetingTimingQuality.Aligned };
        var second = first with { Text = "Second", StartSeconds = 3, EndSeconds = 4 };
        var update = new TranscriptUpdate("First Second", false) { SpeakerTurns = [first, second] };
        engine.Report(update);
        var saved = await writes.Reader.ReadAsync(timeout.Token);
        for (var i = 0; i < 10; i++) engine.Report(update with { SpeakerTurns = [first with { }, second with { }] });
        Assert.Same(saved, session.Document);

        for (var secondIndex = 0; secondIndex <= 5; secondIndex++) observer.Report(secondIndex * 16000, "Alex");
        engine.Report(update);
        var named = await writes.Reader.ReadAsync(timeout.Token);
        Assert.Equal("Alex", named.GetSpeakerName("Speaker 0"));
        Assert.Same(saved.Turns, named.Turns);
        engine.Report(update);
        Assert.Same(named, session.Document);

        await session.RenameSpeakerAsync("Speaker 0", "Manual");
        var renamed = await writes.Reader.ReadAsync(timeout.Token);
        Assert.Equal("Manual", renamed.GetSpeakerName("Speaker 0"));
        observer.Report(16000, "Conflicting");
        engine.Report(update);
        var revoked = await writes.Reader.ReadAsync(timeout.Token);
        Assert.Empty(revoked.AutoSpeakerNames);
        Assert.Equal("Manual", revoked.GetSpeakerName("Speaker 0"));
        engine.Report(update with { SpeakerTurns = [first with { StartSeconds = 0.75 }, second] });
        var corrected = await writes.Reader.ReadAsync(timeout.Token);
        Assert.Equal(0.75, corrected.Turns[0].StartSeconds);
        Assert.Same(revoked.SpeakerNames, corrected.SpeakerNames);
        await session.EndAsync();
    }

    [Fact]
    public async Task NativeSpeakerCorrectionsKeepTimesAndUpdateAudioSource()
    {
        var engine = new Engine([Nemotron, Diarizer]);
        var capture = new CaptureFactory();
        var store = new MeetingStore(_directory);
        await using var session = Create(engine, capture);
        await session.StartAsync(Request);
        Assert.Single(capture.Captures).Send(32000);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            while (engine.ReadBytes < 32000) await Task.Delay(5, timeout.Token);
        engine.Report(new("Display text is not a speaker protocol.", false, "Hello")
        {
            ProcessedSamples = 16000,
            SpeakerTurns = [new("Unknown speaker", 0.2, 0.8, "Hello", true) { TimingQuality = MeetingTimingQuality.Aligned, Source = MeetingAudioSource.Playback }]
        });
        Assert.Equal("Unknown speaker", Assert.Single(session.Document!.Turns).SpeakerId);
        engine.Report(new("Still not a speaker protocol.", false, "Hello")
        {
            ProcessedSamples = 16000,
            SpeakerTurns = [new("Speaker 2", 0.2, 0.8, "Hello", true) { TimingQuality = MeetingTimingQuality.Aligned, Source = MeetingAudioSource.Playback }]
        });
        var turn = Assert.Single(session.Document!.Turns);
        Assert.Equal("Speaker 2", turn.SpeakerId);
        Assert.Equal(MeetingAudioSource.Playback, turn.Source);
        Assert.Equal(0.2, turn.StartSeconds);
        Assert.Equal(0.8, turn.EndSeconds);
        await session.EndAsync();
        var saved = Assert.Single((await store.LoadAsync(session.Document.Id)).Turns);
        Assert.Equal(turn with { IsProvisional = false }, saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMeetingRequiresExplicitSourceTurnsEvenForSilence(bool final)
    {
        var engine = new Engine([Nemotron, Diarizer]);
        await using var session = Create(engine, new());
        await session.StartAsync(Request);

        Assert.Throws<InvalidDataException>(() => engine.Report(new("", final, "")));
        Assert.Throws<InvalidDataException>(() => engine.Report(new("Speaker 0: Hello", final, "Hello")));
        Assert.Throws<InvalidDataException>(() => engine.Report(new("Hello", final, "Hello")
        {
            SpeakerTurns = [new("Speaker 0", 0, 0, "Hello") { Source = MeetingAudioSource.Mixed }]
        }));
        engine.Report(new("Speaker 0: Display only", final, "") { SpeakerTurns = [] });
        await session.EndAsync();
        Assert.Empty(session.Document!.Turns);
        Assert.Equal(MeetingSessionPhase.Completed, session.State.Phase);
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(0, 0, true)]
    [InlineData(0.8, 0.2, false)]
    [InlineData(double.NaN, 0.2, false)]
    public async Task InvalidTimedTurnIsRejected(double start, double end, bool final)
    {
        var engine = new Engine([Nemotron, Diarizer]);
        await using var session = Create(engine, new());
        await session.StartAsync(Request);
        Assert.Throws<InvalidDataException>(() => engine.Report(new("Hello", final, "Hello")
        {
            ProcessedSamples = 0,
            SpeakerTurns = [new("Speaker 0", start, end, "Hello", final)
                { TimingQuality = MeetingTimingQuality.Aligned, Source = MeetingAudioSource.Playback }]
        }));
        Assert.Null(session.Document!.Turns.SingleOrDefault());
        await session.EndAsync();
    }

    private MeetingSession Create(Engine engine, CaptureFactory capture, Func<string?>? modelId = null) =>
        new(() => engine, capture, new(_directory),
            () => new RecognitionOptions(CustomDictionary: "Mother Nature", Backend: NativeBackend.Cpu), getModelId: modelId);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class Engine(IReadOnlyList<AudioModel> models) : IMeetingRecognitionEngine
    {
        private IProgress<TranscriptUpdate>? _progress;
        private TranscriptUpdate _last = new("", false, "") { SpeakerTurns = [] };
        public AudioModel? Model { get; private set; }
        public RecognitionOptions? Options { get; private set; }
        public List<AudioModel> Prepared { get; } = [];
        public Func<AudioModel, Exception?>? PrepareFailure { get; init; }
        public Exception? StreamFailure { get; init; }
        private long _readBytes;
        public long ReadBytes => Interlocked.Read(ref _readBytes);
        public Task<IReadOnlyList<AudioModel>> ConnectAsync(CancellationToken token) => Task.FromResult(models);
        public Task PrepareMeetingAsync(AudioModel model, RecognitionOptions options, CancellationToken token)
        {
            Prepared.Add(model);
            if (PrepareFailure?.Invoke(model) is { } failure) throw failure;
            Model = model;
            Options = options;
            return Task.CompletedTask;
        }
        public async Task StreamMeetingAsync(AudioModel model, ChannelReader<MeetingAudioPacket> audio, RecognitionOptions options,
            IProgress<TranscriptUpdate> progress, CancellationToken token, Action? onReady = null)
        {
            _progress = progress;
            if (StreamFailure is not null) throw StreamFailure;
            onReady?.Invoke();
            await foreach (var packet in audio.ReadAllAsync(token)) Interlocked.Add(ref _readBytes, packet.Playback.Length);
            progress.Report(_last with
            {
                IsFinal = true,
                SpeakerTurns = _last.SpeakerTurns!.Select(turn => turn with { IsProvisional = false }).ToArray()
            });
        }
        public void Report(TranscriptUpdate update)
        {
            _progress!.Report(update);
            _last = update;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
