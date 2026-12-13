using System.Threading.Channels;

namespace Ansible.Core;

public interface IMeetingRecognitionEngine : IAsyncDisposable
{
    Task PrepareMeetingAsync(AudioModel model, RecognitionOptions options, CancellationToken token) => Task.CompletedTask;
    Task<IReadOnlyList<AudioModel>> ConnectAsync(CancellationToken cancellationToken);
    /// <summary>
    /// Every update supplies a cumulative <see cref="TranscriptUpdate.SpeakerTurns"/> snapshot in stream time.
    /// Each turn identifies microphone or playback. Silence has an empty snapshot.
    /// </summary>
    Task StreamMeetingAsync(AudioModel model, ChannelReader<MeetingAudioPacket> audio, RecognitionOptions options,
        IProgress<TranscriptUpdate> progress, CancellationToken cancellationToken, Action? onReady = null);
}
