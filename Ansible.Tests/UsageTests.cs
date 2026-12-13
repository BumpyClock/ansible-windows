using System.Text.Json;
using Ansible.Core;

namespace Ansible.Tests;

public sealed class UsageTests
{
    [Fact]
    public async Task StoreDeduplicatesSessionsAndStoresOnlyUsageData()
    {
        var directory = System.IO.Path.Combine(AppContext.BaseDirectory, "usage-test-" + Guid.NewGuid().ToString("N"));
        var path = System.IO.Path.Combine(directory, "usage.json");
        var store = new UsageStore(path);
        try
        {
            var entry = Entry("moonshine", UsageSource.Dictation, 8, 4);
            var file = Entry("vibevoice", UsageSource.File, 20, 0);
            await store.RecordAsync(entry);
            await store.RecordAsync(entry);
            await store.RecordAsync(file);
            var data = await store.LoadAsync();
            Assert.Equal([entry, file], data.Entries);
            var wire = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("transcript", wire, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("audio", wire, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("path", wire, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("enabled", wire, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CorruptUsageIsNotSilentlyReplaced(bool duplicateIds)
    {
        var directory = System.IO.Path.Combine(AppContext.BaseDirectory, "usage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, "usage.json");
        try
        {
            var entry = Entry("moonshine", UsageSource.Dictation, 8, 4);
            var contents = duplicateIds
                ? JsonSerializer.Serialize(new UsageDocument { Entries = [entry, entry] }, UsageJsonContext.Default.UsageDocument)
                : "{broken";
            await File.WriteAllTextAsync(path, contents);
            var store = new UsageStore(path);
            await Assert.ThrowsAsync(duplicateIds ? typeof(InvalidDataException) : typeof(JsonException),
                () => store.RecordAsync(entry));
            Assert.Equal(contents, await File.ReadAllTextAsync(path));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void WaveformUsesActualPcmEnergy()
    {
        Assert.Equal(0, AudioMeter.Pcm16Level(new byte[80]));
        Assert.Equal(1, AudioMeter.Pcm16Level([0, 128, 0, 128]), 8);
        Assert.Equal(2, AudioMeter.CountWords("  Hello,\nworld. "));
    }

    private static UsageEntry Entry(string model, UsageSource source, int words, double seconds) => new()
    {
        Id = Guid.NewGuid(),
        CompletedAt = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero),
        ModelId = model,
        Source = source,
        Words = words,
        RecordingSeconds = seconds,
        ElapsedSeconds = seconds + 1
    };
}
