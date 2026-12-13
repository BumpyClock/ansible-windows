using System.Diagnostics;
using Ansible.Core;

namespace Ansible.Tests;

public sealed class DeviceBenchmarkTests
{
    [Fact]
    public void WorkerResetsBetweenTrialsAndUsesTheMedianOfThreeAfterWarmup()
    {
        var times = new Queue<double>([800, 105, 112, 95]);
        var needsReset = false;
        var median = DeviceBenchmarkWorker.WarmMedian(() =>
        {
            Assert.False(needsReset);
            needsReset = true;
            return times.Dequeue();
        }, () => needsReset = false);

        Assert.Empty(times);
        Assert.Equal(105, median);
    }

    [Fact]
    public void MeetingTrialProcessesBothSourcesOnOneTimelineAndChecksAnchorsAcrossTurns()
    {
        var pcm = new byte[32000];
        pcm[0] = 1;
        pcm[^1] = 123;
        var playback = new MeetingTurn("Speaker 0", 0, 0.5, "Mother") { Source = MeetingAudioSource.Playback };
        var microphone = new MeetingTurn("You", 0.2, 1, "mother nature") { Source = MeetingAudioSource.Microphone };
        NativeAudioEngine.MeasureMeetingSample(pcm, (audio, progress) =>
        {
            Assert.True(audio.TryRead(out var packet));
            Assert.Equal(pcm, packet.Playback);
            Assert.Equal(pcm, packet.Microphone);
            Assert.False(audio.TryRead(out _));
            Assert.True(audio.Completion.IsCompletedSuccessfully);
            progress.Report(new("Mother", false, "Mother") { SpeakerTurns = [playback] });
            progress.Report(new("Mother mother nature", false, "Mother mother nature") { SpeakerTurns = [playback, microphone] });
            return new("Mother mother nature Nature", true, "Mother mother nature Nature")
            {
                ProcessedSamples = 16000,
                SpeakerTurns = [playback, microphone, playback with { StartSeconds = 0.5, EndSeconds = 1, Text = "Nature" }]
            };
        });
    }

    [Theory]
    [InlineData(MeetingAudioSource.Playback, true)]
    [InlineData(MeetingAudioSource.Playback, false)]
    [InlineData(MeetingAudioSource.Microphone, true)]
    [InlineData(MeetingAudioSource.Microphone, false)]
    public void OneSourceCannotMaskMissingLiveSpeechOrAnIncorrectFinal(MeetingAudioSource missing, bool live)
    {
        var playback = new MeetingTurn("Speaker 0", 0, 1, "Mother Nature") { Source = MeetingAudioSource.Playback };
        var microphone = new MeetingTurn("You", 0, 1, "Mother Nature") { Source = MeetingAudioSource.Microphone };
        var working = missing == MeetingAudioSource.Playback ? microphone : playback;
        var error = Assert.Throws<InvalidDataException>(() =>
            NativeAudioEngine.MeasureMeetingSample(new byte[32000], (_, progress) =>
            {
                progress.Report(new("Mother Nature", false, "Mother Nature")
                    { SpeakerTurns = live ? [working] : [playback, microphone] });
                return new("Mother Nature", true, "Mother Nature")
                {
                    ProcessedSamples = 16000,
                    SpeakerTurns = live ? [playback, microphone] : [working, working with { Source = missing, Text = "wrong" }]
                };
            }));
        Assert.Contains(missing.ToString(), error.Message);
        Assert.True(DeviceBenchmarkWorker.ClassifyFailure(NativeBackend.Vulkan, error).Fatal);
    }

    [Theory]
    [InlineData(false, 16000)]
    [InlineData(true, 15999)]
    [InlineData(true, 32000)]
    public void MeetingTrialRequiresFinalizationOverExactlyOneSampleDuration(bool final, int processed)
    {
        var speaker = new MeetingTurn("Speaker 0", 0, 1, "Mother Nature") { Source = MeetingAudioSource.Playback };
        var update = new TranscriptUpdate("Mother Nature Mother Nature", false, "Mother Nature Mother Nature")
            { SpeakerTurns = [speaker, speaker with { Source = MeetingAudioSource.Microphone, SpeakerId = "You" }] };
        Assert.Throws<InvalidDataException>(() => NativeAudioEngine.MeasureMeetingSample(new byte[32000], (_, progress) =>
        {
            progress.Report(update);
            return update with { ProcessedSamples = processed, IsFinal = final };
        }));
    }

    [Fact]
    public void AutoIsDefaultAndExistingEnumValuesRemainStable()
    {
        Assert.Equal(NativeBackend.Auto, new RecognitionOptions().Backend);
        Assert.Equal(0, (int)NativeBackend.Cpu);
        Assert.Equal(1, (int)NativeBackend.Vulkan);
        new RecognitionOptions().ValidateBackend();
    }

    [Theory]
    [InlineData(100, 100, NativeBackend.Vulkan, DeviceChoiceReason.SameTime)]
    [InlineData(100, 105, NativeBackend.Vulkan, DeviceChoiceReason.GpuPreferredWhenClose)]
    [InlineData(100, 106, NativeBackend.Cpu, DeviceChoiceReason.Faster)]
    [InlineData(120, 90, NativeBackend.Vulkan, DeviceChoiceReason.Faster)]
    public void SelectsFasterWorkingDeviceWithGpuNearTiePreference(double cpu, double gpu, NativeBackend expected,
        DeviceChoiceReason reason)
    {
        var result = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, cpu, null), new(NativeBackend.Vulkan, gpu, null));
        Assert.Equal((expected, reason), (result.Backend, result.Reason));
        Assert.Contains($"{cpu:F1} ms", result.Summary);
        Assert.Contains($"{gpu:F1} ms", result.Summary);
    }

    [Theory]
    [InlineData(4900, 5100, NativeBackend.Cpu, DeviceChoiceReason.KeepsMeetingPace)]     // near tie, only CPU keeps a meeting's pace
    [InlineData(4800, 4900, NativeBackend.Vulkan, DeviceChoiceReason.GpuPreferredWhenClose)]  // near tie, both keep pace
    [InlineData(5200, 5300, NativeBackend.Vulkan, DeviceChoiceReason.GpuPreferredWhenClose)]  // near tie, neither keeps pace; the gate rejects it later
    public void MeetingPaceOutranksTheGpuNearTiePreference(double cpu, double gpu, NativeBackend expected, DeviceChoiceReason reason)
    {
        var limit = DeviceBenchmark.PaceLimitMilliseconds(10000);
        var result = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, cpu, null), new(NativeBackend.Vulkan, gpu, null), limit);
        Assert.Equal((expected, reason), (result.Backend, result.Reason));
    }

    [Theory]
    [InlineData(true, NativeBackend.Vulkan, DeviceChoiceReason.CpuUnavailable)]
    [InlineData(false, NativeBackend.Cpu, DeviceChoiceReason.GpuUnavailable)]
    public void SelectsOnlyWorkingDeviceAndReportsOtherFailure(bool cpuFailed, NativeBackend expected, DeviceChoiceReason reason)
    {
        var result = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, cpuFailed ? null : 100, cpuFailed ? "CPU failed" : null),
            new(NativeBackend.Vulkan, cpuFailed ? 100 : null, cpuFailed ? null : "GPU crashed"));
        Assert.Equal((expected, reason), (result.Backend, result.Reason));
        Assert.Contains(cpuFailed ? "CPU failed" : "GPU crashed", result.Summary);
    }

    [Theory]
    [InlineData(13360, -1, 14072, 0.95)]     // stock "low" diarizer profile on a 4-thread CPU, 2026-10-22; Vulkan skipped
    [InlineData(4330, -1, 14072, 0.31)]      // four-second diarizer chunks on the same CPU
    [InlineData(20000, 1800, 14072, 0.13)]   // Vulkan selected and fast enough
    [InlineData(20000, 8000, 14072, 0.57)]   // Vulkan selected but too slow for a live meeting
    public void MeetingRealTimeGateJudgesTheSelectedDevice(double cpu, double gpu, double audio, double expectedFactor)
    {
        var selection = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, cpu, null),
            gpu < 0 ? new(NativeBackend.Vulkan, null, "skipped") : new(NativeBackend.Vulkan, gpu, null));
        if (expectedFactor > DeviceBenchmark.MaximumMeetingRealTimeFactor)
        {
            var error = Assert.Throws<MeetingRealTimeException>(() => DeviceBenchmark.RequireMeetingRealTime(selection, audio, "model"));
            Assert.Equal(selection.Backend, error.Backend);
            Assert.Equal(expectedFactor, error.RealTimeFactor, 2);
            Assert.Contains($"{expectedFactor:F2}x real time on {selection.Backend}", error.Message);
            Assert.Contains("at most 0.50x", error.Message);
        }
        else Assert.Equal(expectedFactor, DeviceBenchmark.RequireMeetingRealTime(selection, audio, "model"), 2);
    }

    [Fact]
    public void MeetingRealTimeGateRejectsInvalidSampleDurations()
    {
        var selection = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, 100, null), new(NativeBackend.Vulkan, null, "skipped"));
        Assert.Throws<InvalidDataException>(() => DeviceBenchmark.RequireMeetingRealTime(selection, 0, "model"));
        Assert.Throws<InvalidDataException>(() => DeviceBenchmark.RequireMeetingRealTime(selection, double.NaN, "model"));
    }

    [Fact]
    public void BothFailedAndIntegrityFailureAreNotSuccessShapedDefaults()
    {
        Assert.Throws<InvalidOperationException>(() => DeviceBenchmark.Select("key",
            new(NativeBackend.Cpu, null, "failed"), new(NativeBackend.Vulkan, null, "crashed")));
        Assert.Throws<InvalidDataException>(() => DeviceBenchmark.Select("key",
            new(NativeBackend.Cpu, 1, null), new(NativeBackend.Vulkan, null, "integrity failed", true)));
    }

    [Fact]
    public void NativeStatusClassesArePreservedAndControlQualificationAndRetry()
    {
        foreach (var status in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 99 })
        {
            var failure = new NativeExecutionException("opaque native failure", "transcribe the recording", status);
            var fatal = status is not 4 and not 7;
            Assert.Equal(status, failure.StatusCode);
            Assert.Equal(status == 5, failure.IsMemoryFailure);
            Assert.Equal(fatal, failure.IsQualificationFatal);
            Assert.Equal(!fatal, failure.CanRetry);
            var workerResult = DeviceBenchmarkWorker.ClassifyFailure(NativeBackend.Vulkan, failure);
            Assert.Equal(fatal, workerResult.Fatal);
            if (fatal)
            {
                Assert.Throws<InvalidDataException>(() => DeviceBenchmark.Select("status-class",
                    new(NativeBackend.Cpu, 100, null), workerResult));
                var attempts = 0;
                Assert.Same(failure, Assert.Throws<NativeExecutionException>(() =>
                    NativeAutoRecovery.Run<int>(true, new(Backend: NativeBackend.Vulkan), CancellationToken.None,
                        _ => { attempts++; throw failure; }, _ => Assert.Fail("fatal ABI status must not blacklist GPU"))));
                Assert.Equal(1, attempts);
            }
            else
            {
                Assert.Equal(NativeBackend.Cpu, DeviceBenchmark.Select("status-class",
                    new(NativeBackend.Cpu, 100, null), workerResult).Backend);
            }
        }
    }

    [Theory]
    [InlineData("Nemotron ASR decoder graph allocation failed")]
    [InlineData("failed to allocate Nemotron ASR graph")]
    [InlineData("backend buffer allocation failed")]
    [InlineData("vocos CUDA graph alloc failed")]
    [InlineData("Nemotron ASR decoder failed to create graph allocator")]
    [InlineData("Nemotron ASR decoder failed to create joint graph allocator")]
    public void GenericRuntimeAllocationFailureAbortsQualificationAndCannotBlacklistGpu(string message)
    {
        var failure = new NativeExecutionException(message, "process a dictation audio chunk", (int)NativeStatus.Runtime);
        Assert.True(failure.IsMemoryFailure);
        Assert.False(failure.CanRetry);
        var workerResult = DeviceBenchmarkWorker.ClassifyFailure(NativeBackend.Vulkan, failure);
        Assert.True(workerResult.Fatal);
        Assert.Throws<InvalidDataException>(() => DeviceBenchmark.Select("allocation",
            new(NativeBackend.Cpu, 100, null), workerResult));
        var attempts = 0;
        Assert.Same(failure, Assert.Throws<NativeExecutionException>(() =>
            NativeAutoRecovery.Run<int>(true, new(Backend: NativeBackend.Vulkan), CancellationToken.None,
                _ => { attempts++; throw failure; }, _ => Assert.Fail("allocation failure must not poison device selection"))));
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData("Qwen3 ASR prefill graph does not fit in device memory at this size")]
    [InlineData("vkAllocateMemory failed: VK_ERROR_OUT_OF_DEVICE_MEMORY")]
    public void GpuMemoryExhaustionDisqualifiesOnlyTheGpu(string message)
    {
        var failure = new NativeExecutionException(message, "process a dictation audio chunk", (int)NativeStatus.Runtime);
        Assert.True(failure.IsDeviceMemoryFailure);
        var gpu = DeviceBenchmarkWorker.ClassifyFailure(NativeBackend.Vulkan, failure);
        Assert.False(gpu.Fatal);
        Assert.Equal(NativeBackend.Cpu, DeviceBenchmark.Select("device-memory", new(NativeBackend.Cpu, 100, null), gpu).Backend);
        // The same message from the CPU worker is not a GPU limit, and host exhaustion stays fatal on any device.
        Assert.True(DeviceBenchmarkWorker.ClassifyFailure(NativeBackend.Cpu, failure).Fatal);
        var host = new NativeExecutionException("VK_ERROR_OUT_OF_DEVICE_MEMORY after VK_ERROR_OUT_OF_HOST_MEMORY",
            "process a dictation audio chunk", (int)NativeStatus.Runtime);
        Assert.True(DeviceBenchmarkWorker.ClassifyFailure(NativeBackend.Vulkan, host).Fatal);
    }

    [Fact]
    public void BothProbeDeadlinesFitInsideOneRecognitionOperation() =>
        Assert.True(DeviceBenchmark.DeviceDeadline(NativeBackend.Cpu) + DeviceBenchmark.DeviceDeadline(NativeBackend.Vulkan) <
            TimeSpan.FromMinutes(5));

    [Fact]
    public void ConsumedStreamingFailureDoesNotReplayAndUpdatesNextDevice()
    {
        var attempts = new List<NativeBackend>();
        var rejected = false;
        var error = Assert.Throws<InvalidOperationException>(() => NativeAutoRecovery.Run<int>(true,
            new(Backend: NativeBackend.Vulkan), CancellationToken.None, backend =>
            {
                attempts.Add(backend.Backend);
                throw new NativeExecutionException("device lost", "process a dictation audio chunk");
            }, _ => rejected = true, () => true));
        Assert.Equal([NativeBackend.Vulkan], attempts);
        Assert.True(rejected);
        Assert.Contains("Audio was not replayed", error.Message);
    }

    [Fact]
    public void PreInputFailureCanRetryCpuOnce()
    {
        var attempts = new List<NativeBackend>();
        var result = NativeAutoRecovery.Run(true, new(Backend: NativeBackend.Vulkan), CancellationToken.None, backend =>
        {
            attempts.Add(backend.Backend);
            if (backend.Backend == NativeBackend.Vulkan)
                throw new NativeExecutionException("device lost", "start native dictation");
            return "CPU speech";
        }, _ => { }, () => false);
        Assert.Equal("CPU speech", result);
        Assert.Equal([NativeBackend.Vulkan, NativeBackend.Cpu], attempts);
    }

    [Theory]
    [InlineData("validation")]
    [InlineData("teardown")]
    [InlineData("request")]
    [InlineData("cancel")]
    [InlineData("memory")]
    public void NonExecutionOrOwnershipFailureNeverRetries(string kind)
    {
        var count = 0;
        Exception failure = kind switch
        {
            "validation" => new InvalidDataException("invalid audio"),
            "teardown" => new AggregateException(new NativeExecutionException("reset failed")),
            "request" => new NativeExecutionException("invalid request", "set recognition context"),
            "memory" => new NativeExecutionException("VK_ERROR_OUT_OF_DEVICE_MEMORY", "create the native recognition session"),
            _ => new OperationCanceledException()
        };
        var actual = Assert.ThrowsAny<Exception>(() => NativeAutoRecovery.Run<int>(true, new(Backend: NativeBackend.Vulkan),
            CancellationToken.None, _ => { count++; throw failure; }, _ => Assert.Fail("must not blacklist GPU")));
        Assert.Same(failure, actual);
        Assert.Equal(1, count);
    }

    [Fact]
    public void CancellationAndManualBackendNeverFallback()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        foreach (var automatic in new[] { false, true })
        {
            var count = 0;
            Assert.Throws<NativeExecutionException>(() => NativeAutoRecovery.Run<int>(automatic, new(Backend: NativeBackend.Vulkan),
                canceled.Token, _ => { count++; throw new NativeExecutionException("lost", "transcribe the recording"); },
                _ => Assert.Fail("must not blacklist GPU")));
            Assert.Equal(1, count);
        }
    }

    [Fact]
    public void CacheRoundTripKeepsModeKeysSeparateAndDoesNotReturnStaleKey()
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), ".benchmark-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "cache.json");
            var offline = DeviceBenchmark.Select("offline-hash", new(NativeBackend.Cpu, 10, null), new(NativeBackend.Vulkan, 9, null));
            var streaming = DeviceBenchmark.Select("streaming-hash", new(NativeBackend.Cpu, 10, null), new(NativeBackend.Vulkan, 20, null));
            DeviceBenchmark.WriteCache(path, [offline, streaming]);
            var entries = DeviceBenchmark.ReadCache(path);
            Assert.Equal(NativeBackend.Vulkan, entries.Single(value => value.Key == "offline-hash").Backend);
            Assert.Equal(NativeBackend.Cpu, entries.Single(value => value.Key == "streaming-hash").Backend);
            Assert.DoesNotContain(entries, value => value.Key == "changed-native-hash");
            foreach (var corrupt in new[] { "{broken", "null", "[null]", "[{}]", new string('x', 1024 * 1024 + 1) })
            {
                File.WriteAllText(path, corrupt);
                Assert.Empty(DeviceBenchmark.ReadCache(path));
                DeviceBenchmark.WriteCache(path, [offline]);
                Assert.Equal(offline, Assert.Single(DeviceBenchmark.ReadCache(path)));
            }
            DeviceBenchmark.WriteCache(path, [offline with { Cpu = new(NativeBackend.Cpu, null, "failed"),
                Gpu = new(NativeBackend.Vulkan, null, "failed") }]);
            Assert.Empty(DeviceBenchmark.ReadCache(path));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void MeetingPaceSelectionSurvivesCacheRoundTrip()
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), ".benchmark-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "cache.json");
            var selection = DeviceBenchmark.Select("meeting", new(NativeBackend.Cpu, 4900, null),
                new(NativeBackend.Vulkan, 5100, null), 5000);
            DeviceBenchmark.WriteCache(path, [selection]);
            var restored = Assert.Single(DeviceBenchmark.ReadCache(path));
            Assert.Equal(NativeBackend.Cpu, restored.Backend);
            Assert.Equal(DeviceChoiceReason.KeepsMeetingPace, restored.Reason);
            Assert.Equal(5000, restored.PaceLimitMilliseconds);
            Assert.Equal(selection, restored);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void CacheIdentityChangesWithModeHistoryModelNativeSampleAndDeviceSettings()
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), ".benchmark-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var dll = Path.Combine(directory, "native.dll");
            var sample = Path.Combine(directory, "sample.wav");
            File.WriteAllText(dll, "native one");
            File.WriteAllText(sample, "sample one");
            var request = new DeviceBenchmarkRequest(dll, "catalog", "models", sample, "moonshine", NativeBackend.Cpu, 0, 4, 512, "offline", 0);
            var runtime = new DeviceBenchmarkIdentity();
            string Key(DeviceBenchmarkRequest input, string hash = "model-sha") => DeviceBenchmark.Key(input, hash, CancellationToken.None, runtime);
            var original = Key(request);
            Assert.Equal(original, Key(request with
            {
                Library = Path.GetRelativePath(Directory.GetCurrentDirectory(), dll),
                Sample = Path.GetRelativePath(Directory.GetCurrentDirectory(), sample)
            }));
            Assert.NotEqual(original, Key(request with { Mode = "streaming" }));
            Assert.NotEqual(original, Key(request with { History = 4096 }));
            Assert.NotEqual(original, Key(request with { UseDictionary = true }));
            Assert.NotEqual(original, Key(request with { Device = 1 }));
            Assert.NotEqual(original, Key(request with { Threads = 2 }));
            Assert.NotEqual(original, Key(request with { Headroom = 1024 }));
            Assert.NotEqual(original, Key(request with { ModelId = "other-model" }));
            Assert.NotEqual(original, Key(request, "changed-model-sha"));
            Assert.NotEqual(Key(request, "asr-sha|diar-one|low"), Key(request, "asr-sha|diar-two|low"));
            Assert.NotEqual(Key(request, "asr-sha|diar-one|low"), Key(request, "asr-sha|diar-one|very_low"));
            Assert.Equal(original, Key(request with { Backend = NativeBackend.Vulkan }));
            File.WriteAllText(dll, "native two");
            Assert.NotEqual(original, Key(request));
            File.WriteAllText(dll, "native one");
            File.WriteAllText(sample, "sample two");
            Assert.NotEqual(original, Key(request));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void WarmRuntimeIdentityReadsNoContentAndStillChecksDriverAndDllMembership()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Ansible-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var dll = Path.Combine(directory, "native.dll");
            var sibling = Path.Combine(directory, "dependency.dll");
            var sample = Path.Combine(directory, "sample.wav");
            File.WriteAllText(dll, "native bytes");
            File.WriteAllText(sibling, "dependency bytes");
            File.WriteAllText(sample, "sample bytes");
            var reads = new List<string>();
            var hardware = "cpu|adapter|driver-v1";
            var runtime = new DeviceBenchmarkIdentity(() => hardware, (file, token) =>
            {
                reads.Add(file.Name);
                return DeviceBenchmarkIdentity.HashFile(file, token);
            });
            string Read() => runtime.Read(dll, sample, CancellationToken.None);
            var original = Read();
            Assert.Equal(3, reads.Count);
            Assert.Equal(1, reads.Count(path => path == dll));
            reads.Clear();
            Assert.Equal(original, Read());
            Assert.Empty(reads);
            hardware = "cpu|adapter|driver-v2";
            Assert.NotEqual(original, Read());
            Assert.Empty(reads);
            hardware = "cpu|other-adapter|driver-v1";
            Assert.NotEqual(original, Read());
            Assert.Empty(reads);
            hardware = "cpu|adapter|driver-v1";
            var extra = Path.Combine(directory, "extra.dll");
            File.WriteAllText(extra, "new dependency");
            Assert.NotEqual(original, Read());
            Assert.Equal([extra], reads);
            reads.Clear();
            File.Delete(extra);
            Assert.Equal(original, Read());
            Assert.Empty(reads);
            File.Delete(sibling);
            Assert.NotEqual(original, Read());
            Assert.Empty(reads);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("native.dll", false)]
    [InlineData("dependency.dll", false)]
    [InlineData("sample.wav", false)]
    [InlineData("native.dll", true)]
    [InlineData("dependency.dll", true)]
    [InlineData("sample.wav", true)]
    public void RuntimeIdentityRehashesChangedAndReplacedFiles(string changedName, bool replace)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Ansible-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var name in new[] { "native.dll", "dependency.dll", "sample.wav" })
                File.WriteAllText(Path.Combine(directory, name), "original");
            var reads = new List<string>();
            var runtime = new DeviceBenchmarkIdentity(() => "hardware", (file, token) =>
            {
                reads.Add(file.Name);
                return DeviceBenchmarkIdentity.HashFile(file, token);
            });
            string Read() => runtime.Read(Path.Combine(directory, "native.dll"),
                Path.Combine(directory, "sample.wav"), CancellationToken.None);
            var original = Read();
            reads.Clear();
            var changed = Path.Combine(directory, changedName);
            var writeTime = File.GetLastWriteTimeUtc(changed);
            if (replace)
            {
                var replacement = Path.Combine(directory, "replacement");
                File.WriteAllText(replacement, "modified");
                File.SetLastWriteTimeUtc(replacement, writeTime);
                File.SetCreationTimeUtc(replacement, File.GetCreationTimeUtc(changed));
                File.Move(replacement, changed, overwrite: true);
            }
            else
            {
                File.WriteAllText(changed, "modified");
                File.SetLastWriteTimeUtc(changed, writeTime.AddSeconds(1));
            }
            var updated = Read();
            Assert.NotEqual(original, updated);
            Assert.Equal([changed], reads);
            reads.Clear();
            Assert.Equal(updated, Read());
            Assert.Empty(reads);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task MissingAutoResourcesFailExplicitly()
    {
        await using var engine = new NativeAudioEngine("missing.dll", "missing.json", "models");
        await Assert.ThrowsAsync<FileNotFoundException>(() => engine.TranscribeAsync(new() { Id = "test" },
            new([0.1f], 16000, 1), new(), null, CancellationToken.None));
    }

    [Fact]
    public async Task OwnedProbeTimeoutTerminatesAndJoinsProcess()
    {
        var start = PowerShell("Start-Sleep -Seconds 60");
        var result = await DeviceBenchmark.RunProcessAsync(start, NativeBackend.Vulkan, CancellationToken.None, TimeSpan.FromMilliseconds(300));
        Assert.False(result.Working);
        Assert.False(result.Fatal);
        Assert.Contains("terminated", result.Error);
        Assert.Equal(NativeBackend.Cpu, DeviceBenchmark.Select("timed-out-gpu",
            new(NativeBackend.Cpu, 100, null), result).Backend);
    }

    [Fact]
    public async Task ProbeCrashAndMalformedSuccessAreRejected()
    {
        var crash = await DeviceBenchmark.RunProcessAsync(PowerShell("exit 77"), NativeBackend.Vulkan, CancellationToken.None);
        Assert.False(crash.Working);
        Assert.False(crash.Fatal);
        Assert.Contains("77", crash.Error);
        Assert.Equal(NativeBackend.Cpu, DeviceBenchmark.Select("crashed-gpu",
            new(NativeBackend.Cpu, 100, null), crash).Backend);
        await Assert.ThrowsAsync<InvalidDataException>(() => DeviceBenchmark.RunProcessAsync(
            PowerShell("exit 0"), NativeBackend.Vulkan, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => DeviceBenchmark.RunProcessAsync(
            PowerShell("Write-Output 'ANSIBLE_DEVICE_RESULT:{\"Backend\":1,\"Milliseconds\":0,\"Error\":null,\"Fatal\":false}'"),
            NativeBackend.Vulkan, CancellationToken.None));
    }

    [Fact]
    public async Task QualificationProbesCpuThenVulkan()
    {
        var attempts = new List<NativeBackend>();
        var selection = await DeviceBenchmark.QualifyAsync("key", backend =>
        {
            attempts.Add(backend);
            return Task.FromResult(new DeviceBenchmarkResult(backend, 100, null));
        }, CancellationToken.None);
        Assert.Equal([NativeBackend.Cpu, NativeBackend.Vulkan], attempts);
        Assert.Equal(NativeBackend.Vulkan, selection.Backend);
    }

    [Fact]
    public void GpuFailureWithoutQualifiedCpuPreservesOriginalErrorAndDoesNotRetry()
    {
        var prior = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, null, "CPU failed"), new(NativeBackend.Vulkan, 100, null));
        var failure = new NativeExecutionException("GPU failed", "transcribe the recording");
        var attempts = 0;
        var actual = Assert.Throws<NativeExecutionException>(() => NativeAutoRecovery.Run<int>(true,
            new(Backend: NativeBackend.Vulkan), CancellationToken.None,
            _ => { attempts++; throw failure; }, error => DeviceBenchmark.CpuFallback(prior, error)));
        Assert.Same(failure, actual);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void CpuFallbackPreservesTheOriginalBenchmarkTimestamp()
    {
        var measuredAt = new DateTimeOffset(2026, 10, 1, 12, 30, 0, TimeSpan.Zero);
        var prior = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, 100, null), new(NativeBackend.Vulkan, 90, null))
            with { MeasuredAt = measuredAt };

        var fallback = DeviceBenchmark.CpuFallback(prior, new NativeExecutionException("GPU failed", "transcribe the recording"));

        Assert.Equal(NativeBackend.Cpu, fallback.Backend);
        Assert.Equal(measuredAt, fallback.MeasuredAt);
        Assert.Equal(100, fallback.Cpu.Milliseconds);
    }

    [Fact]
    public void UnwritableCacheDoesNotPreventQualifiedCpuRecovery()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Ansible-device-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var prior = DeviceBenchmark.Select("key", new(NativeBackend.Cpu, 100, null), new(NativeBackend.Vulkan, 90, null));
            string? warning = null;
            var attempts = new List<NativeBackend>();
            var result = NativeAutoRecovery.Run(true, new(Backend: NativeBackend.Vulkan), CancellationToken.None, options =>
            {
                attempts.Add(options.Backend);
                if (options.Backend == NativeBackend.Vulkan) throw new NativeExecutionException("GPU failed", "transcribe the recording");
                return "recognized speech";
            }, error => warning = DeviceBenchmark.TryUpdateCache(directory, prior.Key, DeviceBenchmark.CpuFallback(prior, error)));
            Assert.Equal("recognized speech", result);
            Assert.Equal([NativeBackend.Vulkan, NativeBackend.Cpu], attempts);
            Assert.Contains("could not be updated", warning);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ProbeDrainsBothStreamsAndReadsOnlyTheBoundedResultProtocol()
    {
        var result = await DeviceBenchmark.RunProcessAsync(PowerShell(
            "Write-Output ('x' * 100000); [Console]::Error.Write(('e' * 100000)); " +
            "Write-Output 'ANSIBLE_DEVICE_RESULT:{\"Backend\":1,\"Milliseconds\":123.5,\"Error\":null,\"Fatal\":false}'"),
            NativeBackend.Vulkan, CancellationToken.None);
        Assert.True(result.Working);
        Assert.Equal(123.5, result.Milliseconds);
        Assert.Equal(NativeBackend.Vulkan, result.Backend);
    }

    [Fact]
    public async Task OwnedProbeCancellationIsNotADeviceFailure()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeviceBenchmark.RunProcessAsync(
            PowerShell("Start-Sleep -Seconds 60"), NativeBackend.Vulkan, cancellation.Token));
    }

    private static ProcessStartInfo PowerShell(string script)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(value);
        return start;
    }
}
