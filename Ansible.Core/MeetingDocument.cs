using System.Text.Json.Serialization;

namespace Ansible.Core;

public enum MeetingStatus { Recording, Paused, Completed, Interrupted, Starting, Finishing, Failed }

public enum MeetingTimingQuality { Unknown, Chunk, Aligned }
public enum MeetingAudioSource { Mixed, Microphone, Playback }

public sealed record MeetingTurn(string SpeakerId, double StartSeconds, double EndSeconds, string Text, bool IsProvisional = false)
{
    /// <summary>The speaker ID of speech the model could not attribute to a speaker. Saved meetings store this value.</summary>
    public const string UnattributedSpeakerId = "Unknown speaker";

    public MeetingTimingQuality TimingQuality { get; init; }
    public string? OriginalText { get; init; }
    public MeetingAudioSource Source { get; init; }
}

public sealed record MeetingDocument
{
    private const int MaximumTitleLength = 500;
    /// <summary>The title of a meeting nobody has named. Saved meetings store this value.</summary>
    public const string UntitledTitle = "New meeting";

    public int SchemaVersion { get; init; } = 1;
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = UntitledTitle;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public MeetingStatus Status { get; init; } = MeetingStatus.Recording;
    public IReadOnlyList<MeetingTurn> Turns { get; init; } = [];
    public IReadOnlyDictionary<string, string> SpeakerNames { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> AutoSpeakerNames
    {
        get;
        // Source-generated deserialization supplies null for this field in older saved meetings.
        init => field = value ?? new Dictionary<string, string>();
    } = new Dictionary<string, string>();

    [JsonIgnore]
    public bool IsUntitled => IsUntitledTitle(Title);

    /// <summary>The end of the last recognized speech, or null when the meeting has no speech.</summary>
    [JsonIgnore]
    public TimeSpan? SpeechDuration => Turns.Count == 0 ? null : TimeSpan.FromSeconds(Turns.Max(turn => turn.EndSeconds));

    /// <summary>Attributed speakers only; speech the model could not attribute is not a speaker.</summary>
    [JsonIgnore]
    public int SpeakerCount => Turns.Select(turn => turn.SpeakerId)
        .Where(id => id != MeetingTurn.UnattributedSpeakerId).Distinct(StringComparer.Ordinal).Count();

    internal static bool IsUntitledTitle(string title) => string.Equals(title.Trim(), UntitledTitle, StringComparison.Ordinal);

    public string GetSpeakerName(string speakerId) => SpeakerNames.TryGetValue(speakerId, out var name) ? name
        : AutoSpeakerNames.TryGetValue(speakerId, out var automaticName) ? automaticName : speakerId;

    internal MeetingDocument Rename(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        title = title.Trim();
        if (title.Length > MaximumTitleLength)
            throw new ArgumentException($"Meeting titles can contain at most {MaximumTitleLength} characters.", nameof(title));
        return this with { Title = title };
    }

    internal MeetingDocument RenameSpeaker(string speakerId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(speakerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Turns.Any(turn => turn.SpeakerId == speakerId))
            throw new ArgumentException("The speaker does not appear in this meeting.", nameof(speakerId));
        return this with { SpeakerNames = new Dictionary<string, string>(SpeakerNames) { [speakerId] = name.Trim() } };
    }

    internal MeetingDocument ApplyCleanup(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (Status != MeetingStatus.Completed || Turns.Any(turn => turn.IsProvisional))
            throw new InvalidOperationException("End the meeting and finish transcription before cleaning the transcript.");
        if (texts.Count != Turns.Count)
            throw new ArgumentException("Cleanup must contain one text result for every original turn.", nameof(texts));
        var turns = new MeetingTurn[Turns.Count];
        for (var i = 0; i < turns.Length; i++)
        {
            var turn = Turns[i];
            var text = texts[i];
            if (text is null || text.Contains('\0') || string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(turn.Text))
                throw new ArgumentException("Cleanup must retain every existing transcript turn.", nameof(texts));
            turns[i] = turn with { OriginalText = turn.OriginalText ?? turn.Text, Text = text };
        }
        return this with { Turns = turns };
    }

    internal MeetingDocument RevertCleanup() => this with
    {
        Turns = Turns.Select(turn => turn.OriginalText is { } original
            ? turn with { Text = original, OriginalText = null } : turn).ToArray()
    };

    internal void Validate()
    {
        if (SchemaVersion != 1 || Id == Guid.Empty || string.IsNullOrWhiteSpace(Title) || Title.Length > MaximumTitleLength ||
            CreatedAt == default || UpdatedAt < CreatedAt || !Enum.IsDefined(Status) || Turns is null || SpeakerNames is null || AutoSpeakerNames is null)
            throw new InvalidDataException("The meeting transcript has an unsupported or invalid format.");
        foreach (var turn in Turns)
        {
            if (turn is null || string.IsNullOrWhiteSpace(turn.SpeakerId) || turn.Text is null ||
                !double.IsFinite(turn.StartSeconds) || !double.IsFinite(turn.EndSeconds) ||
                turn.StartSeconds < 0 || turn.EndSeconds < turn.StartSeconds || turn.EndSeconds > TimeSpan.MaxValue.TotalSeconds ||
                !Enum.IsDefined(turn.TimingQuality) || !Enum.IsDefined(turn.Source))
                throw new InvalidDataException("The meeting transcript contains an invalid speaker turn.");
        }
        foreach (var speaker in SpeakerNames)
            if (string.IsNullOrWhiteSpace(speaker.Key) || string.IsNullOrWhiteSpace(speaker.Value))
                throw new InvalidDataException("The meeting transcript contains an invalid speaker name.");
        foreach (var speaker in AutoSpeakerNames)
            if (string.IsNullOrWhiteSpace(speaker.Key) || string.IsNullOrWhiteSpace(speaker.Value))
                throw new InvalidDataException("The meeting transcript contains an invalid automatic speaker name.");
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(MeetingDocument))]
internal partial class MeetingJsonContext : JsonSerializerContext;
