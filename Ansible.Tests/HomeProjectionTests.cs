using Ansible.Core;
using System.Globalization;

namespace Ansible;

public sealed class HomeProjectionTests
{
    [Theory]
    [InlineData("en-GB")]
    [InlineData("de-DE")]
    public void HistoryUsesTheUsersTwentyFourHourClock(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var local = new DateTime(2026, 10, 20, 15, 5, 0);
            var item = History(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)), "speech");

            var row = new HomeHistoryEntry(item, Named("Model"));

            Assert.Equal("15:05", row.TimeText);
            Assert.Contains("Word count unavailable", row.MetadataText);
            Assert.Contains("00:05", row.MetadataText);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void FilteringHistoryShowsOnlyTheMatchingDateGroup()
    {
        var today = new DateTime(2026, 10, 20);
        DateTimeOffset Local(int day) => new(today.AddDays(day).AddHours(12),
            TimeZoneInfo.Local.GetUtcOffset(today.AddDays(day).AddHours(12)));
        HomeHistoryItem[] items = [History(Local(0), "newest"), History(Local(0), "another"), History(Local(-1), "older")];

        var model = HomeHistoryProjection.Create(items, "OLDER", false, _ => Named("Speech model"), today);

        var group = Assert.Single(model.Groups);
        Assert.Equal("Yesterday", group.Label);
        var entry = Assert.Single(group.Entries);
        Assert.Equal("older", entry.Text);
        Assert.Equal("Speech model", entry.Model?.Name);
    }

    [Theory]
    [InlineData(0, "FirstRun")]
    [InlineData(2, "NothingSaved")]
    [InlineData(null, "NothingSaved")]
    public void EmptyHistoryClaimsNoDictationsOnlyWhenUsageKnowsThereWereNone(int? dictations, string kind)
    {
        var model = HomeHistoryProjection.Create([], "", false, _ => null, new DateTime(2026, 10, 20));

        var empty = HomeHistoryProjection.EmptyState(model, "", dictations);

        Assert.NotNull(empty);
        Assert.Equal(kind, empty.Kind.ToString());
        if (empty.Kind == HomeHistoryEmptyKind.FirstRun) Assert.Equal("No dictations yet", empty.Title);
        else Assert.DoesNotContain("No dictations", empty.Title);
    }

    [Fact]
    public void EmptyHistoryExplainsLifetimeDictationsItDoesNotHold()
    {
        var model = HomeHistoryProjection.Create([], "", false, _ => null, new DateTime(2026, 10, 20));

        var several = HomeHistoryProjection.EmptyState(model, "", 2)!;
        var one = HomeHistoryProjection.EmptyState(model, "", 1)!;
        var unknown = HomeHistoryProjection.EmptyState(model, "", null)!;

        Assert.Equal("New dictations appear here. 2 earlier dictations are no longer saved.", several.Detail);
        Assert.Equal("New dictations appear here. Your earlier dictation is no longer saved.", one.Detail);
        Assert.Equal("New dictations appear here.", unknown.Detail);
        Assert.All(new[] { several, one, unknown }, empty => Assert.Equal("No saved dictations", empty.Title));
    }

    [Fact]
    public void EmptyHistoryWithAStorageErrorDoesNotClaimTranscriptsWereRemoved()
    {
        var model = HomeHistoryProjection.Create([], "", false, _ => null, new DateTime(2026, 10, 20), "Saved history could not be loaded.");

        var empty = HomeHistoryProjection.EmptyState(model, "", 2)!;

        Assert.Equal(HomeHistoryEmptyKind.NothingSaved, empty.Kind);
        Assert.DoesNotContain("no longer saved", empty.Detail);
        Assert.Contains("may be missing", empty.Detail);
    }

    [Fact]
    public void HomeNamesModelsLikeSpeechModelsAndKeepsTheCatalogNameForTheTooltip()
    {
        var entry = new NativeModelEntry
        {
            Id = "kroko", Family = "kroko_asr", Mode = "streaming", Filename = "model.gguf", Bytes = 1,
            Sha256 = new string('0', 64), DisplayName = "Kroko English Community 64-L Q8", Precision = "Q8_0"
        };
        var name = HomeModelName.From(entry);
        var item = History(DateTimeOffset.Now, "speech");

        var history = HomeHistoryProjection.Create([item], "", false, _ => name, DateTime.Today);
        var insights = HomeInsightsProjection.Create(new UsageDocument
        {
            Entries = [new UsageEntry { Id = Guid.NewGuid(), CompletedAt = DateTimeOffset.Now, ModelId = "kroko",
                Source = UsageSource.Dictation, Words = 1, RecordingSeconds = 1, ElapsedSeconds = 1 }]
        }, null, _ => name, DateOnly.FromDateTime(DateTime.Today), TimeZoneInfo.Local);

        Assert.Equal(ModelNames.Plain(entry), name.Name);
        Assert.Equal("Kroko English Community 64-L", name.Name);
        Assert.Equal("Kroko English Community 64-L Q8", name.FullName);
        Assert.EndsWith("· Kroko English Community 64-L", Assert.Single(Assert.Single(history.Groups).Entries).MetadataText);
        var row = Assert.Single(Stats(insights).Models);
        Assert.Equal("Kroko English Community 64-L", row.DisplayName);
        Assert.Equal("Kroko English Community 64-L Q8", row.FullName);
    }

    [Fact]
    public void SearchWithoutMatchesNamesTheQueryAndMatchingRowsShowNoEmptyState()
    {
        var item = History(DateTimeOffset.Now, "speech");
        var today = DateTime.Today;

        var missed = HomeHistoryProjection.Create([item], "absent", false, _ => null, today);
        var matched = HomeHistoryProjection.Create([item], "speech", false, _ => null, today);

        var empty = HomeHistoryProjection.EmptyState(missed, "absent", 0);
        Assert.NotNull(empty);
        Assert.Equal(HomeHistoryEmptyKind.NoMatches, empty.Kind);
        Assert.Contains("\"absent\"", empty.Detail);
        Assert.Null(HomeHistoryProjection.EmptyState(matched, "speech", 0));
    }

    [Fact]
    public void HistoryGroupsOutsideTheCurrentYearNameTheYear()
    {
        var today = new DateTime(2026, 10, 20);
        var lastYear = new DateTime(2025, 12, 31, 12, 0, 0);
        var item = History(new DateTimeOffset(lastYear, TimeZoneInfo.Local.GetUtcOffset(lastYear)), "old");

        var model = HomeHistoryProjection.Create([item], "", false, _ => null, today);

        Assert.Equal(lastYear.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture),
            Assert.Single(model.Groups).Label);
    }

    [Fact]
    public void MissingUsageStaysUnknownAndLoadedEmptyUsageShowsZero()
    {
        var today = new DateOnly(2026, 10, 20);
        var missing = HomeInsightsProjection.Create(null, "Cannot read local usage.", _ => null, today, TimeZoneInfo.Utc);
        var loaded = HomeInsightsProjection.Create(new UsageDocument(), null, _ => null, today, TimeZoneInfo.Utc);

        Assert.Equal("Cannot read local usage.", Assert.IsType<HomeUsageUnavailable>(missing.Usage).Message);
        Assert.Null(missing.Dictations);
        Assert.Null(missing.UsageWarning);
        var empty = Stats(loaded);
        Assert.Equal("0", empty.SessionsText);
        Assert.Equal("0", empty.WordsText);
        Assert.Equal(0.ToString("N1"), empty.MicrophoneMinutesText);
        Assert.Null(empty.StreakText);
        Assert.Equal(0, empty.Dictations);
        Assert.Equal(0, loaded.Dictations);
        Assert.Equal("--", empty.PaceText);
        Assert.Empty(empty.Models);
        Assert.True(HomeInsightsProjection.CreateActivity(empty.HourlyActivity, today, false).IsEmpty);
    }

    [Fact]
    public void UnavailableUsageWithoutAnErrorSaysStatisticsAreNotAvailableYet()
    {
        var missing = HomeInsightsProjection.Create(null, null, _ => null, new DateOnly(2026, 10, 20), TimeZoneInfo.Utc);

        Assert.Equal("Usage statistics are not available yet.", Assert.IsType<HomeUsageUnavailable>(missing.Usage).Message);
    }

    [Fact]
    public void InsightsKeepExistingCountsAndExposeLaterUsageWriteFailures()
    {
        const string error = "Local counts could not be saved because the background usage queue is full.";
        var view = HomeInsightsProjection.Create(new UsageDocument(), error, _ => null,
            new DateOnly(2026, 10, 20), TimeZoneInfo.Utc);

        Assert.Equal("0", Stats(view).SessionsText);
        Assert.Equal(error, view.UsageWarning);
    }

    [Fact]
    public void InsightsCountDictationWordsAndCompareModelsAgainstAllSessions()
    {
        var time = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
        UsageEntry Entry(string model, UsageSource source, int words, int seconds) => new()
        {
            Id = Guid.NewGuid(), CompletedAt = time, ModelId = model, Source = source, Words = words,
            RecordingSeconds = seconds, ElapsedSeconds = 1
        };
        var document = new UsageDocument
        {
            Entries = [Entry("primary", UsageSource.Dictation, 30, 30), Entry("primary", UsageSource.Dictation, 30, 60),
                Entry("file", UsageSource.File, 600, 0)]
        };

        var model = Stats(HomeInsightsProjection.Create(document, null, Named, new DateOnly(2026, 10, 20), TimeZoneInfo.Utc));

        Assert.Equal("2", model.SessionsText);
        Assert.Equal(2, model.Dictations);
        Assert.Equal("60", model.WordsText);
        Assert.Equal("40", model.PaceText);
        Assert.Equal(["primary", "file"], model.Models.Select(row => row.DisplayName));
        Assert.Equal(2, model.Models[0].Sessions);
        Assert.All(model.Models, row => Assert.Equal(3, row.MaximumSessions));
        Assert.Equal(1.5.ToString("N1"), model.MicrophoneMinutesText);
    }

    [Fact]
    public void FilesAloneRankTheFiveMostUsedModelsWithoutCreatingDictationActivity()
    {
        var today = new DateOnly(2026, 10, 20);
        var usage = new UsageDocument
        {
            Entries = new[] { "e", "a", "d", "c", "b", "f", "f" }.Select(id => new UsageEntry
            {
                Id = Guid.NewGuid(), CompletedAt = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero),
                ModelId = id, Source = UsageSource.File, Words = 60, RecordingSeconds = 0, ElapsedSeconds = 1
            }).ToArray()
        };

        var model = Stats(HomeInsightsProjection.Create(usage, null, Named, today, TimeZoneInfo.Utc));

        Assert.Equal(["f", "a", "b", "c", "d"], model.Models.Select(row => row.DisplayName));
        Assert.Equal(2, Assert.Single(model.Models, row => row.IsPrimary).Sessions);
        Assert.All(model.Models, row => Assert.Equal(7, row.MaximumSessions));
        Assert.Equal("0", model.SessionsText);
        Assert.Equal("0", model.WordsText);
        Assert.Equal("--", model.PaceText);
        Assert.Null(model.StreakText);
        Assert.Null(model.LastDictationText);
        Assert.True(HomeInsightsProjection.CreateActivity(model.HourlyActivity, today, false).IsEmpty);
    }

    [Fact]
    public void UnknownDictationWordsDoNotBecomeZeroOrAnIncompleteHeadline()
    {
        var time = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
        var usage = new UsageDocument
        {
            Entries =
            [
                new UsageEntry { Id = Guid.NewGuid(), CompletedAt = time, ModelId = "model",
                    Source = UsageSource.Dictation, Words = null, RecordingSeconds = 120, ElapsedSeconds = 1 },
                new UsageEntry { Id = Guid.NewGuid(), CompletedAt = time, ModelId = "model",
                    Source = UsageSource.Dictation, Words = 30, RecordingSeconds = 60, ElapsedSeconds = 1 }
            ]
        };

        var today = new DateOnly(2026, 10, 20);
        var model = Stats(HomeInsightsProjection.Create(usage, null, _ => null, today, TimeZoneInfo.Utc));

        Assert.Equal("--", model.WordsText);
        Assert.Equal("--", model.PaceText);
        Assert.Equal("2", model.SessionsText);
        Assert.Equal(3.ToString("N1"), model.MicrophoneMinutesText);
        Assert.Contains("no word count", model.Footnote);
        Assert.Equal("2 dictations", HomeInsightsProjection.CreateActivity(model.HourlyActivity, today, false).TotalText);
    }

    [Fact]
    public void UnknownFileWordsDoNotHideMeasuredDictationWords()
    {
        var time = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
        var usage = new UsageDocument
        {
            Entries =
            [
                new UsageEntry { Id = Guid.NewGuid(), CompletedAt = time, ModelId = "model",
                    Source = UsageSource.Dictation, Words = 60, RecordingSeconds = 30, ElapsedSeconds = 1 },
                new UsageEntry { Id = Guid.NewGuid(), CompletedAt = time, ModelId = "file",
                    Source = UsageSource.File, Words = null, RecordingSeconds = 0, ElapsedSeconds = 1 }
            ]
        };

        var model = Stats(HomeInsightsProjection.Create(usage, null, Named, new DateOnly(2026, 10, 20), TimeZoneInfo.Utc));

        Assert.Equal("60", model.WordsText);
        Assert.Equal("120", model.PaceText);
        Assert.Equal(2, model.Models.Count);
        Assert.Equal("1", model.SessionsText);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 30)]
    public void ActivityWindowIncludesTodayAndExactlyTheRequestedLocalDays(bool month, int days)
    {
        var today = new DateOnly(2026, 10, 20);
        var start = today.AddDays(1 - days);
        HomeActivityHour[] activity =
        [
            new(start.AddDays(-1), 0, 100),
            new(start, 6, 2),
            new(today.AddDays(-1), 12, 4),
            new(today, 18, 1),
            new(today.AddDays(1), 23, 100)
        ];

        var chart = HomeInsightsProjection.CreateActivity(activity, today, month);

        Assert.Equal(24, chart.Hours.Count);
        Assert.Equal(Enumerable.Range(0, 24), chart.Hours.Select(hour => hour.Hour));
        Assert.Equal(start.ToString("d MMM"), chart.StartText);
        Assert.Equal(today.ToString("d MMM"), chart.EndText);
        Assert.Equal("7 dictations", chart.TotalText);
        Assert.Equal("7", chart.TotalValueText);
        Assert.Equal("dictations", chart.UnitText);
        Assert.Contains(days.ToString(), chart.PeriodText);
        Assert.Equal("4 dictations", chart.ScaleText);
        Assert.Equal(2, chart.Hours[6].Dictations);
        Assert.Equal(4, chart.Hours[12].Dictations);
        Assert.Equal(1, chart.Hours[18].Dictations);
        Assert.Equal(0, chart.Hours[0].Dictations);
        Assert.Equal(0, chart.Hours[23].Dictations);
        Assert.Equal(7, chart.Hours.Sum(hour => hour.Dictations));
        Assert.Contains("1 dictation", chart.Hours[18].Description);
        Assert.DoesNotContain("1 dictations", chart.Hours[18].Description);
    }

    [Fact]
    public void DictationActivityReinterpretsTheSameEntriesInTheSelectedTimeZoneAndExcludesFiles()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test West", TimeSpan.FromHours(-7), "Test West", "Test West");
        var today = new DateOnly(2026, 10, 20);
        UsageEntry Entry(int hour, UsageSource source) => new()
        {
            Id = Guid.NewGuid(), CompletedAt = new DateTimeOffset(2026, 10, 20, hour, 0, 0, TimeSpan.Zero),
            ModelId = "model", Source = source, Words = 10,
            RecordingSeconds = source == UsageSource.Dictation ? 10 : 0, ElapsedSeconds = 1
        };
        var usage = new UsageDocument
        {
            Entries = [Entry(6, UsageSource.Dictation), Entry(7, UsageSource.Dictation), Entry(8, UsageSource.File)]
        };

        var model = Stats(HomeInsightsProjection.Create(usage, null, Named, today, zone));
        var utc = Stats(HomeInsightsProjection.Create(usage, null, Named, today, TimeZoneInfo.Utc));

        Assert.Equal("2 days streak", model.StreakText);
        Assert.Equal(3, Assert.Single(model.Models).Sessions);
        var chart = HomeInsightsProjection.CreateActivity(model.HourlyActivity, today, false);
        Assert.Equal(1, chart.Hours[23].Dictations);
        Assert.Equal(1, chart.Hours[0].Dictations);
        Assert.Equal(0, chart.Hours[1].Dictations);
        Assert.Equal("1 day streak", utc.StreakText);
        var utcChart = HomeInsightsProjection.CreateActivity(utc.HourlyActivity, today, false);
        Assert.Equal(1, utcChart.Hours[6].Dictations);
        Assert.Equal(1, utcChart.Hours[7].Dictations);
        Assert.Equal("2 dictations", utcChart.TotalText);
    }

    [Fact]
    public void LastDictationIsTheNewestLocalDictationDayAndOmittedWhenUsageIsIncomplete()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test West", TimeSpan.FromHours(-7), "Test West", "Test West");
        var today = new DateOnly(2026, 10, 20);
        UsageEntry Entry(DateTimeOffset completed, UsageSource source) => new()
        {
            Id = Guid.NewGuid(), CompletedAt = completed, ModelId = "model", Source = source, Words = 10,
            RecordingSeconds = source == UsageSource.Dictation ? 10 : 0, ElapsedSeconds = 1
        };
        var usage = new UsageDocument
        {
            Entries =
            [
                Entry(new DateTimeOffset(2026, 9, 2, 3, 0, 0, TimeSpan.Zero), UsageSource.Dictation),
                Entry(new DateTimeOffset(2026, 8, 30, 12, 0, 0, TimeSpan.Zero), UsageSource.Dictation),
                Entry(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero), UsageSource.File)
            ]
        };
        var lastYear = new UsageDocument
        {
            Entries = [Entry(new DateTimeOffset(2025, 12, 30, 12, 0, 0, TimeSpan.Zero), UsageSource.Dictation)]
        };

        var model = Stats(HomeInsightsProjection.Create(usage, null, Named, today, zone));
        var older = Stats(HomeInsightsProjection.Create(lastYear, null, Named, today, zone));
        var incomplete = Stats(HomeInsightsProjection.Create(usage, "Local counts could not be saved.", Named, today, zone));
        var none = Stats(HomeInsightsProjection.Create(new UsageDocument(), null, Named, today, zone));

        Assert.Equal($"Last dictation {new DateOnly(2026, 9, 1).ToString("d MMM", CultureInfo.CurrentCulture)}", model.LastDictationText);
        Assert.Equal($"Last dictation {new DateOnly(2025, 12, 30).ToString("d MMM yyyy", CultureInfo.CurrentCulture)}", older.LastDictationText);
        Assert.Null(incomplete.LastDictationText);
        Assert.Null(none.LastDictationText);
        Assert.IsType<HomeUsageUnavailable>(HomeInsightsProjection.Create(null, null, Named, today, zone).Usage);
    }

    [Fact]
    public void FileSessionsDoNotExtendTheDictationStreak()
    {
        var today = new DateOnly(2026, 10, 20);
        UsageEntry Entry(int day, UsageSource source) => new()
        {
            Id = Guid.NewGuid(), CompletedAt = new DateTimeOffset(2026, 10, day, 12, 0, 0, TimeSpan.Zero),
            ModelId = "model", Source = source, Words = 10,
            RecordingSeconds = source == UsageSource.Dictation ? 10 : 0, ElapsedSeconds = 1
        };
        var usage = new UsageDocument
        {
            Entries = [Entry(20, UsageSource.File), Entry(19, UsageSource.Dictation),
                Entry(18, UsageSource.Dictation), Entry(17, UsageSource.File)]
        };

        var model = Stats(HomeInsightsProjection.Create(usage, null, Named, today, TimeZoneInfo.Utc));
        var nextDay = Stats(HomeInsightsProjection.Create(usage, null, Named, today.AddDays(1), TimeZoneInfo.Utc));

        Assert.Equal("2 days streak", model.StreakText);
        Assert.Null(nextDay.StreakText);
        Assert.Equal("2", nextDay.SessionsText);
    }

    [Fact]
    public void EmptyActivityHasNoHighlightedDotsAndAnExplicitEmptyState()
    {
        var chart = HomeInsightsProjection.CreateActivity([], new DateOnly(2026, 10, 20), false);

        Assert.True(chart.IsEmpty);
        Assert.Equal("0 dictations", chart.TotalText);
        Assert.Equal("0 dictations", chart.ScaleText);
        Assert.Equal(24, chart.Hours.Count);
        Assert.All(chart.Hours, hour =>
        {
            Assert.Equal(0, hour.Dictations);
            Assert.Contains("0 dictations", hour.Description);
        });
        var dots = HomeInsightsProjection.CreateClockDots(chart.Hours);
        Assert.NotEmpty(dots);
        Assert.DoesNotContain(dots, dot => dot.IsActive);
    }

    [Fact]
    public void ClockCombinesTheSameCompletionHourAcrossDaysAndScalesAgainstItsBusiestHour()
    {
        var today = new DateOnly(2026, 10, 20);
        HomeActivityHour[] activity = [new(today, 0, 1), new(today.AddDays(-1), 0, 1), new(today, 6, 4)];

        var chart = HomeInsightsProjection.CreateActivity(activity, today, false);

        Assert.Equal("6 dictations", chart.TotalText);
        Assert.Equal(2, chart.Hours[0].Dictations);
        Assert.Equal(4, chart.Hours[6].Dictations);
        var dots = HomeInsightsProjection.CreateClockDots(chart.Hours);
        var midnight = dots.Where(dot => dot.X > 160 && dot.Y < 160).ToArray();
        var six = dots.Where(dot => dot.X > 160 && dot.Y > 160).ToArray();
        Assert.Equal(20, midnight.Count(dot => dot.IsActive));
        Assert.Equal(40, six.Count(dot => dot.IsActive));
        Assert.DoesNotContain(dots, dot => dot.X < 160 && dot.IsActive);
        Assert.All(dots, dot =>
        {
            var radius = Math.Sqrt(Math.Pow(dot.X - 160, 2) + Math.Pow(dot.Y - 160, 2));
            Assert.InRange(radius, 75.99, 121.01);
            Assert.InRange(dot.X, 38, 282);
            Assert.InRange(dot.Y, 38, 282);
        });
    }

    [Fact]
    public void ClockKeepsSparseActivityVisibleAndUsesSingularUnits()
    {
        var today = new DateOnly(2026, 10, 20);
        var single = HomeInsightsProjection.CreateActivity([new(today, 18, 1)], today, false);
        var sparse = HomeInsightsProjection.CreateActivity([new(today, 18, 1), new(today, 6, 100)], today, false);

        Assert.Equal("1 dictation", single.TotalText);
        Assert.Equal("dictation", single.UnitText);
        Assert.Equal("1 dictation", single.ScaleText);
        var dots = HomeInsightsProjection.CreateClockDots(sparse.Hours);
        Assert.Contains(dots, dot => dot.IsActive && dot.X < 160 && dot.Y < 160);
        Assert.DoesNotContain(dots, dot => dot.IsActive && dot.X < 160 && dot.Y > 160);
    }

    [Fact]
    public void ClockCombinesRepeatedLocalHoursAtTheDaylightSavingTransition()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        var today = new DateOnly(2026, 11, 1);
        var usage = new UsageDocument
        {
            Entries = [Entry(8), Entry(9)]
        };
        UsageEntry Entry(int hour) => new()
        {
            Id = Guid.NewGuid(), CompletedAt = new DateTimeOffset(2026, 11, 1, hour, 30, 0, TimeSpan.Zero),
            ModelId = "model", Source = UsageSource.Dictation, Words = 10, RecordingSeconds = 10, ElapsedSeconds = 1
        };

        var model = Stats(HomeInsightsProjection.Create(usage, null, _ => Named("Model"), today, zone));
        var chart = HomeInsightsProjection.CreateActivity(model.HourlyActivity, today, false);

        Assert.Equal("1 day streak", model.StreakText);
        Assert.Equal(2, chart.Hours[1].Dictations);
        Assert.Equal(2, chart.Hours.Sum(hour => hour.Dictations));
    }

    [Theory]
    [InlineData(TextDeliveryStatus.Verified, "Inserted", "Inserted", false)]
    [InlineData(TextDeliveryStatus.CleanupFailed, "Not verified", "Unverified", false)]
    [InlineData(TextDeliveryStatus.Sent, "Not verified", "Unverified", false)]
    [InlineData(TextDeliveryStatus.Partial, "Partially inserted", "NotInserted", true)]
    [InlineData(TextDeliveryStatus.Rejected, "Not inserted", "NotInserted", true)]
    public void HistoryTagNamesTheReportedInsertionOutcome(TextDeliveryStatus status, string label, string tone, bool needsCopy)
    {
        var item = History(DateTimeOffset.Now, "speech") with { Delivery = status };

        var tag = new HomeHistoryEntry(item, null).Tag;

        Assert.NotNull(tag);
        Assert.Equal(label, tag.Label);
        Assert.Equal(tone, tag.Tone.ToString());
        Assert.Equal(needsCopy, tag.NeedsCopy);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TextDeliveryStatus.Deferred)]
    public void HistoryTagIsAbsentWithoutAReportedInsertion(TextDeliveryStatus? status)
    {
        var item = History(DateTimeOffset.Now, "speech") with { Delivery = status };

        Assert.Null(new HomeHistoryEntry(item, null).Tag);
    }

    [Fact]
    public async Task FailedReleaseOfPartialPasteNeverClaimsInsertionOrReplaysInput()
    {
        var insertions = 0;
        var sentKeys = new List<WindowsTextTarget.KeyboardEvent[]>();
        var delivery = new FinalTextDelivery((_, _) =>
        {
            insertions++;
            var result = WindowsTextTarget.SendPasteChord(PasteShortcut.ControlV, keys =>
            {
                sentKeys.Add(keys);
                return sentKeys.Count == 1 ? 1u : 0u;
            }, _ => throw new InvalidOperationException("A partial chord must not wait."), () => false);
            return Task.FromResult(result!.Value);
        }, () => true, () => false);

        await delivery.RunAsync(Task.FromResult(new SessionOutcome(SessionOutcomeKind.Completed,
            new RecognitionResult("speech", "speech"))), CancellationToken.None);

        Assert.Equal(1, insertions);
        Assert.False(delivery.Sent);
        Assert.Equal(TextDeliveryStatus.CleanupFailed, delivery.Delivery!.Value.Status);
        Assert.Contains("release", delivery.Error);
        Assert.All(sentKeys.Skip(1), keys =>
        {
            var key = Assert.Single(keys);
            Assert.Equal((ushort)0x11, key.Key.VirtualKey);
            Assert.Equal(2u, key.Key.Flags);
        });
        var tag = new HomeHistoryEntry(History(DateTimeOffset.Now, "speech") with
            { Delivery = delivery.Delivery.Value.Status }, null).Tag!;
        Assert.Equal("Not verified", tag.Label);
        Assert.Equal(HomeHistoryTagTone.Unverified, tag.Tone);
        Assert.Contains("keys", tag.Meaning);
        Assert.DoesNotContain("clipboard", tag.Meaning, StringComparison.OrdinalIgnoreCase);
    }

    private static HomeModelName Named(string id) => new(id, id);

    private static HomeUsageStats Stats(HomeInsightsViewModel model) => Assert.IsType<HomeUsageStats>(model.Usage);

    private static HomeHistoryItem History(DateTimeOffset time, string text) =>
        new(Guid.NewGuid(), time, text, "model", null, TimeSpan.FromSeconds(5));
}
