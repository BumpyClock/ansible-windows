using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace Ansible.Core;

public static partial class DeviceBenchmarkWorker
{
    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);

    public static async Task<int> RunAsync(string[] args)
    {
        if (OperatingSystem.IsWindows()) SetErrorMode(0x0001 | 0x0002);
        DeviceBenchmarkRequest? request = null;
        DeviceBenchmarkResult result;
        try
        {
            if (args.Length != 2 || args[0] != "--device-benchmark" || args[1].Length > 32768)
                throw new InvalidDataException("Expected a bounded device benchmark request.");
            request = JsonSerializer.Deserialize(Convert.FromBase64String(args[1]), DeviceBenchmarkJson.Default.DeviceBenchmarkRequest)
                ?? throw new InvalidDataException("Device benchmark request is null.");
            if (request.Backend is not NativeBackend.Cpu and not NativeBackend.Vulkan ||
                request.Mode is not "offline" and not "streaming" || request.History is not 0 and not NativeAudioEngine.MeetingHistorySteps ||
                request.Mode == "offline" && request.History != 0 || request.Device < 0)
                throw new InvalidDataException("Device benchmark request contains invalid options.");
            var engine = new NativeAudioEngine(request.Library, request.Catalog, request.Models, request.Threads, request.Headroom);
            try
            {
                var models = await engine.ConnectAsync(CancellationToken.None);
                var model = models.SingleOrDefault(value => value.Id == request.ModelId)
                    ?? throw new InvalidDataException("Benchmark model is not admitted.");
                var audio = await new AudioInputReader().ReadRecordingAsync(request.Sample, CancellationToken.None);
                if (audio.SampleRate != 16000 || audio.Channels != 1 || audio.Samples.Length > 16000 * 30)
                    throw new InvalidDataException("Benchmark requires at most 30 seconds of public 16 kHz mono audio.");
                var milliseconds = await engine.BenchmarkAsync(model, audio,
                    CreateOptions(request, model), request.Mode, request.History);
                result = new(request.Backend, milliseconds, null);
            }
            finally
            {
                // Worker success is emitted only after reset, native disposal, and engine disposal succeed.
                try { await engine.DisposeAsync(); }
                catch (Exception error) { throw new AggregateException("Device probe teardown failed.", error); }
            }
        }
        catch (Exception error)
        {
            result = ClassifyFailure(request?.Backend ?? NativeBackend.Cpu, error);
        }
        Console.WriteLine(DeviceBenchmark.ResultPrefix + JsonSerializer.Serialize(result, DeviceBenchmarkJson.Default.DeviceBenchmarkResult));
        return result.Working ? 0 : 1;
    }

    internal static RecognitionOptions CreateOptions(DeviceBenchmarkRequest request, AudioModel model)
    {
        if (request.UseDictionary && (model.Family != "kroko_asr" || !model.SupportsCustomDictionary))
            throw new InvalidDataException("Hotword qualification requires the Kroko dictionary adapter.");
        // Benchmark public wording, never place the user's vocabulary in worker arguments or caches.
        return new(CustomDictionary: request.UseDictionary ? "Mother Nature" : "",
            Backend: request.Backend, DeviceIndex: request.Device);
    }

    internal static DeviceBenchmarkResult ClassifyFailure(NativeBackend backend, Exception error)
    {
        var message = error.Message.Length <= 4096 ? error.Message : error.Message[..4096];
        // A GPU that runs out of its own memory cannot run this model, so only that device is disqualified and Auto
        // can use a qualified CPU. Host memory and every other fatal class still abort qualification.
        var fatal = error is not NativeExecutionException native ||
            native.IsQualificationFatal && !(backend == NativeBackend.Vulkan && native.IsDeviceMemoryFailure);
        return new(backend, null, message, fatal);
    }

    internal static double WarmMedian(Func<double> trial, Action? reset)
    {
        trial();
        var measurements = new double[3];
        for (var index = 0; index < measurements.Length; index++)
        {
            reset?.Invoke();
            measurements[index] = trial();
        }
        Array.Sort(measurements);
        return measurements[measurements.Length / 2];
    }
}

public sealed partial class NativeAudioEngine
{
    internal Task<double> BenchmarkAsync(AudioModel model, WaveAudio audio, RecognitionOptions options, string mode, int history) =>
        RunExclusiveAsync(() => NativeOperation.Run(() =>
        {
            var token = CancellationToken.None;
            var decodedBytes = NativeMemory.ValidateAudio(audio, token);
            if (history > 0)
            {
                RequireMeetingModel(model);
                var pcm = SamplePcm(audio);
                return DeviceBenchmarkWorker.WarmMedian(() => WithMeetingStreams(model, options, token, Measure), Reset);

                double Measure(MeetingStreams streams)
                {
                    var elapsed = MeasureMeetingSample(pcm, (reader, updates) => ProcessMeeting(streams, reader, updates, token));
                    if (ModelSelectionPolicy.RequiresCompanion(model) && streams.Diarization?.HasSpeakerActivity != true)
                        throw new InvalidDataException("The public sample produced no speaker activity during paired qualification.");
                    return elapsed;
                }
            }

            EnsureSession(model, mode, decodedBytes, options, token);
            return DeviceBenchmarkWorker.WarmMedian(() =>
            {
                var stopwatch = Stopwatch.StartNew();
                var result = Recognize();
                stopwatch.Stop();
                RequireSampleSpeech(result.SpeechText);
                return stopwatch.Elapsed.TotalMilliseconds;
            }, mode == "streaming" ? Reset : null);

            void Reset()
            {
                try { CleanupStream(true); }
                catch (Exception error) { throw new AggregateException("Benchmark stream reset failed.", error); }
            }

            RecognitionResult Recognize()
            {
                if (mode == "offline")
                {
                    using var request = CreateRequest(options, token);
                    SetRequestAudio(request, audio);
                    NativeAudioApi.Check(NativeAudioApi.SessionRun(_session!.DangerousGetHandle(), request.DangerousGetHandle(), out var pointer),
                        "benchmark public sample");
                    using var owned = new NativeAudioHandle(pointer, NativeHandleKind.Result);
                    return ReadResult(pointer, model.Family!, token);
                }
                return StreamCore(model, SampleReader(SamplePcm(audio)), options, new InlineProgress(_ => { }), token, null);
            }
        }, success =>
        {
            try { CleanupOperation(success); }
            catch (Exception error) { throw new AggregateException("Benchmark reset or teardown failed.", error); }
        }), CancellationToken.None);

    internal static double MeasureMeetingSample(byte[] pcm,
        Func<ChannelReader<MeetingAudioPacket>, IProgress<TranscriptUpdate>, TranscriptUpdate> process)
    {
        // Both recognizers receive the public speech over one shared timeline.
        var packet = new MeetingAudioPacket(pcm, pcm);
        var audio = SampleReader(packet);
        var live = new HashSet<MeetingAudioSource>();
        var progress = new InlineProgress(update =>
        {
            if (update.IsFinal || update.SpeakerTurns is null) return;
            foreach (var turn in update.SpeakerTurns)
                if (!string.IsNullOrWhiteSpace(turn.Text)) live.Add(turn.Source);
        });
        var stopwatch = Stopwatch.StartNew();
        var final = process(audio, progress);
        stopwatch.Stop();
        if (!final.IsFinal || final.ProcessedSamples != packet.Samples || final.SpeakerTurns is null)
            throw new InvalidDataException("Meeting qualification did not finalize the full public sample.");
        foreach (var source in new[] { MeetingAudioSource.Playback, MeetingAudioSource.Microphone })
        {
            if (!live.Contains(source))
                throw new InvalidDataException($"The public sample produced no live {source} speech during meeting qualification.");
            RequireSampleSpeech(MergeSpeech(final.SpeakerTurns.Where(turn => turn.Source == source)), source.ToString());
        }
        return stopwatch.Elapsed.TotalMilliseconds;
    }

    private static void RequireSampleSpeech(string? speech, string source = "recognition")
    {
        if (speech?.Contains("mother nature", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidDataException($"Public sample {source} did not contain the required Mother Nature speech anchor.");
    }

    private static ChannelReader<T> SampleReader<T>(T packet)
    {
        var channel = Channel.CreateBounded<T>(1);
        channel.Writer.TryWrite(packet);
        channel.Writer.Complete();
        return channel.Reader;
    }

    private static byte[] SamplePcm(WaveAudio audio)
    {
        var pcm = new byte[audio.Samples.Length * 2];
        for (var index = 0; index < audio.Samples.Length; index++)
        {
            var sample = (short)Math.Clamp((int)Math.Round(audio.Samples[index] * 32768), short.MinValue, short.MaxValue);
            pcm[index * 2] = (byte)sample;
            pcm[index * 2 + 1] = (byte)(sample >> 8);
        }
        return pcm;
    }
}
