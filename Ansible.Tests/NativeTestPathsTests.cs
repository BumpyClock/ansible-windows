using System.Runtime.InteropServices;
using Ansible.Core;

namespace Ansible.Tests;

public sealed class NativeTestPathsTests
{
    [Theory]
    [InlineData(Architecture.X64, "native")]
    [InlineData(Architecture.Arm64, "native-arm64")]
    public void DefaultsMatchTheTestProcess(Architecture architecture, string runtime)
    {
        var paths = NativeTestPaths.Resolve(true, architecture);
        Assert.EndsWith(Path.Combine(".runtime", runtime, "audiocpp.dll"), paths.Library);
        Assert.EndsWith(Path.Combine(".runtime", "models"), paths.Models);
        Assert.EndsWith(Path.Combine(".runtime", "validation", "sample_16k.wav"), paths.Sample);
        Assert.True(File.Exists(paths.Catalog));
    }

    [Theory]
    [InlineData(Architecture.X64)]
    [InlineData(Architecture.Arm64)]
    public void ExplicitAssetsOverrideEveryDefaultExceptTheRepositoryCatalog(Architecture architecture)
    {
        var paths = NativeTestPaths.Resolve(true, architecture, "custom-native", "weights", "input.wav");
        Assert.Equal(Path.Combine("custom-native", "audiocpp.dll"), paths.Library);
        Assert.Equal("weights", paths.Models);
        Assert.Equal("input.wav", paths.Sample);
        Assert.EndsWith(Path.Combine("tools", "audio-models.json"), paths.Catalog);
    }

    [Theory]
    [InlineData(false, Architecture.X64)]
    [InlineData(true, Architecture.X86)]
    [InlineData(true, Architecture.Arm)]
    public void OverridesCannotEnableAnUnsupportedProcess(bool windows, Architecture architecture) =>
        Assert.Throws<PlatformNotSupportedException>(() => NativeTestPaths.Resolve(windows, architecture, "custom"));

    [Fact]
    public async Task SpeakerDiscoveryRequiresTheCompanionOnlyForPairedModels()
    {
        const string selected = "nemotron-asr-0.6b-q8";
        const string other = "kroko-en-64l-q8";
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var paths = NativeTestPaths.Resolve(true, Architecture.Arm64, directory.FullName,
                directory.FullName, Path.Combine(directory.FullName, "sample.wav"));
            var entries = await NativeModelCatalog.LoadAsync(paths.Catalog);
            string Weight(string id) => Path.Combine(paths.Models, entries.Single(entry => entry.Id == id).Filename);

            var missing = SpeakerModelFactAttribute.MissingAssets(paths, selected);
            Assert.NotNull(missing);
            foreach (var file in new[] { paths.Library, paths.Sample, Weight(selected), Weight(AudioModelDefaults.DiarizationModelId) })
            {
                Assert.Contains(file, missing);
                File.WriteAllBytes(file, []);
            }
            Assert.DoesNotContain(Weight(other), missing);
            Assert.Null(SpeakerModelFactAttribute.MissingAssets(paths, selected));
            Assert.Contains(Weight(other), SpeakerModelFactAttribute.MissingAssets(paths, other));
            File.Delete(Weight(AudioModelDefaults.DiarizationModelId));
            const string vibeVoice = "vibevoice-streaming-1.5b-q4";
            File.WriteAllBytes(Weight(vibeVoice), []);
            Assert.Null(SpeakerModelFactAttribute.MissingAssets(paths, vibeVoice));
            Assert.Contains(Weight(AudioModelDefaults.DiarizationModelId), SpeakerModelFactAttribute.MissingAssets(paths, selected));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
