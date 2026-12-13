namespace Ansible.Core;

public sealed class MeetingAudioTimeline
{
    private const int Capacity = 16000 * 30;
    private readonly object _gate = new();
    private readonly float[] _samples = new float[Capacity];
    private long _end;

    public void Append(byte[] pcm)
    {
        if (pcm.Length % 2 != 0) throw new ArgumentException("Complete PCM16 samples are required.");
        lock (_gate)
        {
            for (var index = 0; index < pcm.Length; index += 2)
                _samples[(_end++) % Capacity] = (short)(pcm[index] | pcm[index + 1] << 8) / 32768f;
        }
    }

    public (WaveAudio Audio, long StartSample)? Clip(long end, double latestChunkStartSeconds)
    {
        lock (_gate)
        {
            var ringStart = Math.Max(0, _end - Capacity);
            if (end <= ringStart || end > _end || latestChunkStartSeconds < ringStart / 16000d) return null;
            var samples = new float[checked((int)(end - ringStart))];
            for (var index = 0; index < samples.Length; index++) samples[index] = _samples[(ringStart + index) % Capacity];
            return (new(samples, 16000, 1), ringStart);
        }
    }
}
