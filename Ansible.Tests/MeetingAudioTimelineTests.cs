using Ansible.Core;

namespace Ansible.Tests;

public sealed class MeetingAudioTimelineTests
{
    [Fact]
    public void RingRetainsOnlyThirtySecondsAndUsesSampleClock()
    {
        var timeline = new MeetingAudioTimeline();
        timeline.Append(new byte[16000 * 2 * 31]);
        var clip = timeline.Clip(31 * 16000, 1)!.Value;
        Assert.Equal(16000, clip.StartSample);
        Assert.Equal(30 * 16000, clip.Audio.Samples.Length);
        Assert.Null(timeline.Clip(16000, 1));
        Assert.Null(timeline.Clip(32 * 16000, 1));
        Assert.Null(timeline.Clip(30 * 16000, 0.99));
    }

    [Fact]
    public void PcmConversionRetainsSignedSamples()
    {
        var timeline = new MeetingAudioTimeline();
        timeline.Append([0, 128, 255, 127]);
        Assert.Equal(new[] { -1f, 32767 / 32768f }, timeline.Clip(2, 0)!.Value.Audio.Samples);
        Assert.Throws<ArgumentException>(() => timeline.Append([1]));
    }
}
