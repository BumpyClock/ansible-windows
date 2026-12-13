using Ansible.Core;
using System.Globalization;

namespace Ansible;

internal sealed record HomeModelName(string Name, string FullName)
{
    internal static HomeModelName From(NativeModelEntry entry) =>
        new(ModelNames.Plain(entry), entry.DisplayName ?? entry.Id);
}

internal sealed record HomeModelViewModel(string DisplayName, string FullName, int Sessions, int MaximumSessions, bool IsPrimary);

internal sealed record HomeActivityHour(DateOnly Day, int Hour, int Dictations);

internal sealed record HomeClockHour(int Hour, int Dictations, string Description);

internal readonly record struct HomeClockDot(double X, double Y, bool IsActive);

internal sealed record HomeActivityViewModel(
    string PeriodText,
    string TotalText,
    string TotalValueText,
    string UnitText,
    string ScaleText,
    string StartText,
    string EndText,
    bool IsEmpty,
    IReadOnlyList<HomeClockHour> Hours);

internal abstract record HomeUsage;

internal sealed record HomeUsageStats(
    string PaceText,
    string SessionsText,
    string WordsText,
    string MicrophoneMinutesText,
    string Footnote,
    IReadOnlyList<HomeModelViewModel> Models,
    IReadOnlyList<HomeActivityHour> HourlyActivity,
    string? StreakText,
    int Dictations,
    string? LastDictationText,
    string? Warning) : HomeUsage;

internal sealed record HomeUsageUnavailable(string Message) : HomeUsage;

internal sealed record HomeInsightsViewModel(DateOnly Today, HomeUsage Usage)
{
    public string? UsageWarning => (Usage as HomeUsageStats)?.Warning;

    public int? Dictations => (Usage as HomeUsageStats)?.Dictations;
}

internal static class HomeInsightsProjection
{
    internal const string UnknownNumber = "--";

    internal static HomeInsightsViewModel Create(
        UsageDocument? usage,
        string? usageError,
        Func<string, HomeModelName?> modelName,
        DateOnly today,
        TimeZoneInfo timeZone)
    {
        if (usage is null)
        {
            return new HomeInsightsViewModel(today,
                new HomeUsageUnavailable(usageError ?? "Usage statistics are not available yet."));
        }

        var modelSessions = new Dictionary<string, int>(StringComparer.Ordinal);
        var hours = new Dictionary<(DateOnly Day, int Hour), int>();
        var dictations = 0;
        var missingWordCounts = 0;
        long? words = 0;
        double microphoneSeconds = 0;
        DateTimeOffset? lastDictation = null;
        foreach (var entry in usage.Entries)
        {
            modelSessions[entry.ModelId] = modelSessions.GetValueOrDefault(entry.ModelId) + 1;
            if (entry.Source != UsageSource.Dictation) continue;

            dictations++;
            words += entry.Words;
            if (entry.Words is null) missingWordCounts++;
            microphoneSeconds += entry.RecordingSeconds;
            var local = TimeZoneInfo.ConvertTime(entry.CompletedAt, timeZone);
            var hour = (DateOnly.FromDateTime(local.DateTime), local.Hour);
            hours[hour] = hours.GetValueOrDefault(hour) + 1;
            if (lastDictation is null || local > lastDictation) lastDictation = local;
        }

        var activeDays = hours.Keys.Select(hour => hour.Day).ToHashSet();
        var streak = 0;
        var cursor = activeDays.Contains(today) ? today : today.AddDays(-1);
        while (activeDays.Contains(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        var models = modelSessions.OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(5).Select((pair, index) =>
            {
                var name = modelName(pair.Key);
                return new HomeModelViewModel(name?.Name ?? "Unknown model", name?.FullName ?? pair.Key,
                    pair.Value, usage.Entries.Count, index == 0);
            }).ToArray();
        var pace = microphoneSeconds > 0 ? words * 60.0 / microphoneSeconds : null;
        var footnote = missingWordCounts > 0
            ? $"Word count and pace unavailable. {missingWordCounts:N0} {(missingWordCounts == 1 ? "dictation has" : "dictations have")} no word count. Microphone time includes pauses."
            : dictations == 0 ? "No completed dictations yet." : "Pace uses microphone time, including pauses.";
        return new HomeInsightsViewModel(today, new HomeUsageStats(
            PaceText: pace?.ToString("N0", CultureInfo.CurrentCulture) ?? UnknownNumber,
            SessionsText: dictations.ToString("N0", CultureInfo.CurrentCulture),
            WordsText: words?.ToString("N0", CultureInfo.CurrentCulture) ?? UnknownNumber,
            MicrophoneMinutesText: (microphoneSeconds / 60).ToString("N1", CultureInfo.CurrentCulture),
            Footnote: footnote,
            Models: models,
            HourlyActivity: hours.Select(pair =>
                new HomeActivityHour(pair.Key.Day, pair.Key.Hour, pair.Value)).ToArray(),
            StreakText: streak == 0 ? null : $"{streak:N0} {(streak == 1 ? "day" : "days")} streak",
            Dictations: dictations,
            LastDictationText: usageError is null && lastDictation is { } day
                ? $"Last dictation {day.ToString(day.Year == today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture)}"
                : null,
            Warning: usageError));
    }

    internal static HomeActivityViewModel CreateActivity(
        IReadOnlyList<HomeActivityHour> activity, DateOnly today, bool month)
    {
        var days = month ? 30 : 7;
        var start = today.AddDays(1 - days);
        var counts = new int[24];
        foreach (var item in activity)
        {
            if (item.Day >= start && item.Day <= today) counts[item.Hour] += item.Dictations;
        }
        var maximum = counts.Max();
        var total = counts.Sum(count => (long)count);
        var hours = counts.Select((count, hour) =>
        {
            var unit = count == 1 ? "dictation" : "dictations";
            return new HomeClockHour(hour, count,
                $"{hour:00}:00 to {hour:00}:59 local time: {count:N0} {unit}");
        }).ToArray();
        return new HomeActivityViewModel(
            $"Last {days} days",
            $"{total:N0} {(total == 1 ? "dictation" : "dictations")}",
            total.ToString("N0", CultureInfo.CurrentCulture),
            total == 1 ? "dictation" : "dictations",
            $"{maximum:N0} {(maximum == 1 ? "dictation" : "dictations")}",
            start.ToString("d MMM", CultureInfo.CurrentCulture),
            today.ToString("d MMM", CultureInfo.CurrentCulture),
            total == 0, hours);
    }

    internal static IReadOnlyList<HomeClockDot> CreateClockDots(IReadOnlyList<HomeClockHour> hours)
    {
        const int rings = 10;
        const int spokesPerHour = 4;
        var maximum = hours.Max(hour => hour.Dictations);
        var dots = new List<HomeClockDot>(24 * spokesPerHour * rings);
        foreach (var hour in hours)
        {
            var filledRings = maximum == 0 || hour.Dictations == 0 ? 0
                : Math.Max(1, (int)Math.Ceiling(hour.Dictations * (double)rings / maximum));
            for (var spoke = 0; spoke < spokesPerHour; spoke++)
            {
                var angle = (hour.Hour + (spoke + 0.5) / spokesPerHour) * Math.Tau / 24 - Math.PI / 2;
                for (var ring = 0; ring < rings; ring++)
                {
                    var radius = 76 + ring * 5;
                    dots.Add(new HomeClockDot(160 + Math.Cos(angle) * radius,
                        160 + Math.Sin(angle) * radius, ring < filledRings));
                }
            }
        }
        return dots;
    }
}
