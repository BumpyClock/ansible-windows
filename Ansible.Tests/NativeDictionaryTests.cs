using System.Reflection;
using System.Threading.Channels;
using Ansible.Core;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Ansible.Tests;

public sealed class NativeDictionaryTests(ITestOutputHelper output)
{
    [Theory]
    [Trait("Category", "NativeIntegration")]
    [InstalledDictionaryModel("vibevoice-streaming-1.5b-q4", "vibevoice-asr-streaming-1.5b-q4_k.gguf",
        "vibevoice_asr_streaming", "streaming", false)]
    [InstalledDictionaryModel("vibevoice-asr-7b-q8", "vibevoice-asr-q8_0.gguf",
        "vibevoice_asr", "offline", false)]
    [InstalledDictionaryModel("qwen3-asr-0.6b-q8", "qwen3-asr-0.6b-q8_0.gguf",
        "qwen3_asr", "streaming", true)]
    [InstalledDictionaryModel("kroko-en-64l-q8", "kroko-en-community-64-l-q8_0.gguf",
        "kroko_asr", "streaming", true)]
    public async Task RecognizesPublicSampleWithNonEmptyDictionary(
        string modelId, string filename, string family, string mode, bool plainSpeech)
    {
        var paths = NativeTestPaths.Current();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var entries = await NativeModelCatalog.LoadAsync(paths.Catalog, timeout.Token);
        var entry = Assert.Single(entries, candidate => candidate.Id == modelId);
        Assert.Equal(filename, entry.Filename);
        Assert.Equal(family, entry.Family);
        Assert.Equal(mode, entry.Mode);
        Assert.True(entry.SupportsCustomDictionary);
        await using var engine = new NativeAudioEngine(paths.Library, paths.Catalog, paths.Models, threads: 2);
        var models = await engine.ConnectAsync(timeout.Token);
        var model = Assert.Single(models, candidate => candidate.Id == modelId);
        Assert.True(model.SupportsCustomDictionary);
        Assert.Equal(plainSpeech, model.HasPlainSpeechText);
        Assert.True(model.CanInsertDictation);
        var options = new RecognitionOptions(CustomDictionary: "Mother Nature\nUnited States", Backend: NativeBackend.Cpu);
        var input = new AudioInputReader();
        var decoded = await input.ReadRecordingAsync(paths.Sample, timeout.Token);
        var wav = await engine.TranscribeAsync(model, decoded, options, null, timeout.Token);
        AssertResult(wav, plainSpeech);
        output.WriteLine($"WAV succeeded: model={modelId}; verified bytes={entry.Bytes}; SHA256={entry.Sha256}; dictionary nonempty=true; authoritative speech={wav.SpeechText is not null}.");
        if (mode == "streaming")
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var audio = Channel.CreateBounded<byte[]>(1);
            await audio.Writer.WriteAsync(await input.ReadReplayAsync(paths.Sample, timeout.Token), timeout.Token);
            audio.Writer.Complete();
            var live = await engine.StreamAsync(model, audio.Reader, options, null, timeout.Token);
            AssertResult(live, plainSpeech);
            output.WriteLine($"Stream succeeded: model={modelId}; authoritative speech={live.SpeechText is not null}; spoken words={live.SpokenWords?.ToString() ?? "unknown"}.");
        }
    }

    private static void AssertResult(RecognitionResult result, bool plainSpeech)
    {
        Assert.False(string.IsNullOrWhiteSpace(result.DisplayText));
        if (plainSpeech)
            Assert.False(string.IsNullOrWhiteSpace(result.SpeechText));
        if (result.SpeechText is null)
            Assert.Null(result.SpokenWords);
        else
            Assert.Equal(AudioMeter.CountWords(result.SpeechText), result.SpokenWords);
    }

    public sealed class InstalledDictionaryModelAttribute : DataAttribute
    {
        private readonly object[] _data;

        public InstalledDictionaryModelAttribute(string modelId, string filename, string family, string mode, bool plainSpeech)
        {
            _data = [modelId, filename, family, mode, plainSpeech];
            var paths = NativeTestPaths.ForDiscovery(out var skip);
            if (paths is null)
            {
                Skip = skip;
                return;
            }
            var path = Path.Combine(paths.Models, filename);
            if (!File.Exists(path))
                Skip = $"Native dictionary qualification unavailable for {modelId}: model weights are not installed at '{path}'. No download is performed.";
        }

        public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [_data];
    }
}
