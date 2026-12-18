using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ChojemaTickerBar;

UiText.Use(UiLanguage.Korean);
var now = DateTimeOffset.Parse("2026-11-24T14:00:00+09:00");
var evening = new DateTimeOffset(new DateTime(2026, 11, 24, 23, 59, 0, DateTimeKind.Local));
var midnight = new DateTimeOffset(new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Local));
var state = new TickerState
{
    Items =
    [
        new("메모"),
        new("나중 일정", now.AddHours(2)),
        new("고정 메모", Pinned: true),
        new("지난 일정", now),
        new("완료 메모", Completed: true),
        new("가까운 일정", now.AddMinutes(10))
    ],
    AtBottom = true
};

var directory = Directory.CreateTempSubdirectory("ChojemaTickerBar-checks-");
string path = Path.Combine(directory.FullName, "state.json");
try
{
    var afterDelete = (state with { FontSize = 30, Ai = new(Enabled: true) }).DeleteItem(0, now);
    var reverted = afterDelete.WithSettingsFrom(state);
    Assert(reverted.FontSize == state.FontSize && reverted.Ai == state.Ai &&
        reverted.Items == afterDelete.Items && reverted.DeletedItems == afterDelete.DeletedItems &&
        reverted.DeletedItems.Length == 1, "Undo settings without reverting item changes or trash");
    var ai = new AiOptions(Enabled: true, Only: true);
    var limits = System.Text.Json.Nodes.JsonNode.Parse("""{"primary":{"windowDurationMins":300,"usedPercent":18}}""");
    var (five, week) = CodexRateLimitParser.Parse(limits);
    var usage = new Usage("Codex", five, week);
    Assert(usage.Format(ai, now)?.Text == "Codex  5시간 82% 남음", "Codex remaining");
    Assert(AiUsage.PollInterval("Codex").TotalSeconds == 60 && AiUsage.PollInterval("Antigravity").TotalSeconds == 60 &&
        AiUsage.PollInterval("Claude Code").TotalSeconds == 15, "Usage polling intervals");
    var gauges = new Usage("Test", new(100, null), new(0, null)).Format(ai with { Used = true }, now)!;
    Assert(gauges.Five is { Remaining: 0 } f && gauges.Week is { Remaining: 100 } w &&
        gauges.Text[f.Offset..].StartsWith("100%") && gauges.Text[w.Offset..].StartsWith("0%") &&
        usage.Format(ai, now)?.Five?.Remaining == 82, "Rings always represent remaining quota");
    var sundayReset = new DateTimeOffset(new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Local));
    Assert(JsonSerializer.Deserialize<AiOptions>("{}")!.Display == ServiceDisplay.Icon &&
        JsonSerializer.Deserialize<AiOptions>("""{"Display":99}""")!.Display == ServiceDisplay.Icon &&
        JsonSerializer.Deserialize<AiOptions>(JsonSerializer.Serialize(ai with { Display = ServiceDisplay.Name }))!.Display == ServiceDisplay.Name,
        "Service icon default, invalid value and saved selection");
    var resetOptions = ai with { Reset = true };
    var resetText = new Usage("Codex", new(25, sundayReset), new(40, sundayReset))
        .Format(resetOptions, sundayReset.AddHours(-2))!.Text;
    Assert(resetText.Contains("5시간 75% 남음(14:00 초기화/2시간 0분 후)") &&
        resetText.Contains("주간 60% 남음(日 14:00 초기화/2시간 0분 후)"), "Short and weekly reset formats");
    Assert(new Usage("Codex", new(25, midnight.AddMinutes(90)), null)
        .Format(resetOptions, midnight.AddMinutes(-30))!.Text.Contains("남음(내일 01:30 초기화/2시간 0분 후)"), "Overnight reset");
    var weekly = new Usage("Codex", null, new(40, sundayReset));
    string WeeklyAt(TimeSpan left) => weekly.Format(resetOptions, sundayReset - left)!.Text;
    Assert(WeeklyAt(new TimeSpan(3, 4, 40, 0)).Contains("(日 14:00 초기화/3일 4시간 후)") &&
        WeeklyAt(TimeSpan.FromDays(1).Add(TimeSpan.FromSeconds(1))).Contains("1일 0시간 후") &&
        WeeklyAt(TimeSpan.FromDays(1)).Contains("24시간 0분 후") &&
        WeeklyAt(new TimeSpan(23, 59, 0)).Contains("23시간 59분 후") &&
        WeeklyAt(TimeSpan.FromSeconds(1)).Contains("0시간 1분 후") &&
        weekly.Format(resetOptions, sundayReset) is null, "Weekly reset boundary and expiry");
    var shortLimit = new Usage("Codex", new(25, sundayReset), null);
    Assert(shortLimit.Format(resetOptions, sundayReset.AddMinutes(-74).AddSeconds(-5))!.Text
        .Contains("남음(14:00 초기화/1시간 15분 후)") &&
        shortLimit.Format(resetOptions, sundayReset.AddSeconds(-1))!.Text.Contains("0시간 1분 후") &&
        shortLimit.Format(resetOptions, sundayReset) is null &&
        !shortLimit.Format(ai, sundayReset.AddMinutes(-10))!.Text.Contains("초기화"), "Reset countdown and expiry");
    var cache = ClaudeUsageRecord.FromJson("""{"capturedAt":1790000000,"sevenDay":{"usedPercent":12,"resetsAt":1900000000}}""");
    Assert(new Usage("Claude Code", null, cache?.Weekly).Format(ai with { Reset = true, Used = true }, now)!.Text
        .Contains("주간 12% 사용("), "Claude usage and reset");
    Assert(new Usage("expired", new(10, now), null).Format(ai, now) is null, "Expired quota");
    var geminiOnly = ai with { ClaudeGpt = false };
    var claudeGptOnly = ai with { Gemini = false };
    Assert(geminiOnly.Includes("Gemini Models") && geminiOnly.Includes("Gemini 4 Argon") &&
        !geminiOnly.Includes("Claude and GPT models") && claudeGptOnly.Includes("Claude and GPT models") &&
        !claudeGptOnly.Includes("Gemini Models") && claudeGptOnly.Includes(null), "Independent Antigravity groups");
    Assert(!JsonSerializer.Deserialize<AiOptions>("""{"Antigravity":false}""")!.Includes("Gemini Models") &&
        JsonSerializer.Deserialize<AiOptions>("""{"Antigravity":true}""")!.Includes("Claude and GPT models"),
        "Preserve old Antigravity settings");
    var parsed = AntigravityUsageParser.Parse("""{"status":"SUCCESS","num_turns":0,"command":{"name":"usage","data":{"groups":[{"name":"Gemini","buckets":[{"window":"5h","remaining_fraction":0.75}]}]}}}""");
    Assert(parsed.Groups.Single().FiveHour?.RemainingPercent == 75 &&
        AntigravityUsageParser.Parse("""{"status":"SUCCESS","num_turns":1}""").Status == AntigravityParseStatus.Unsafe, "Antigravity usage only");
    var mixed = new TickerState { Items = [new("memo")], FeedLines = ["feed"], AiLines = [new("quota")] };
    Assert(!mixed.Ai.Enabled && mixed.GetContent(now).Labels.Length == 2, "AI off by default");
    Assert((mixed with { Ai = ai with { Only = false } }).GetContent(now).Labels.Length == 3, "Mixed usage");
    var only = mixed with { Ai = ai };
    only.Save(path);
    Assert(only.GetContent(now).Labels.SequenceEqual(["quota"]) && TickerState.Load(path).Ai == ai &&
        !File.ReadAllText(path).Contains("quota"), "AI settings persist without readings");
    if (OperatingSystem.IsWindows())
    {
        string startupFolder = Path.Combine(directory.FullName, "Startup");
        string executable = Path.Combine(directory.FullName, "ChojemaTickerBar.exe");
        File.WriteAllBytes(executable, []);
        var registration = new StartupRegistration(startupFolder, executable);
        Assert(!registration.IsEnabled() && !Directory.Exists(startupFolder),
            "Automatic sign-in launch should be off without creating a startup entry.");

        registration.SetEnabled(true);
        var reopened = new StartupRegistration(startupFolder, executable);
        Assert(reopened.IsEnabled(), "An existing app shortcut should show startup launch as enabled.");
        reopened.SetEnabled(false);
        Assert(!registration.IsEnabled(), "Disabling startup launch should remove the app shortcut.");

        string otherExecutable = Path.Combine(directory.FullName, "Other.exe");
        File.WriteAllBytes(otherExecutable, []);
        var other = new StartupRegistration(startupFolder, otherExecutable);
        other.SetEnabled(true);
        try
        {
            registration.SetEnabled(false);
            throw new InvalidOperationException("A shortcut to another app should be rejected.");
        }
        catch (IOException)
        {
            Assert(other.IsEnabled(), "The shortcut to the other app should remain intact.");
        }
    }

    string[] screens = [@"\\.\DISPLAY1", @"\\.\DISPLAY2", @"\\.\DISPLAY3"];
    Assert(TickerState.TargetMonitors(null, screens, screens[1]).SequenceEqual([screens[1]]) &&
        TickerState.TargetMonitors("*", screens, screens[1]).SequenceEqual(screens) &&
        TickerState.TargetMonitors($@"{screens[2]};\\.\DISPLAY9;{screens[0]}", screens, screens[1])
            .SequenceEqual([screens[0], screens[2]]) &&
        TickerState.TargetMonitors(@"\\.\DISPLAY9", screens, screens[1]).SequenceEqual([screens[1]]) &&
        TickerState.TargetMonitors("*", [], "").SequenceEqual([""]),
        "Monitor selection should resolve one, several or all connected displays and fall back to the main one.");

    state.Save(path);
    var loaded = TickerState.Load(path);
    Assert(loaded.AtBottom && !loaded.AlwaysOnTop && loaded.Items.SequenceEqual(state.Items),
        "Items and settings should survive a save and reload.");
    Assert(loaded.ActiveItems(now).Select(item => item.Text)
        .SequenceEqual(new[] { "고정 메모", "가까운 일정", "나중 일정", "메모" }),
        "The ticker should omit completed and expired entries and order the remaining entries.");
    var list = new TickerState
    {
        Items =
        [
            new("다", now.AddDays(5)), new("완료", now.AddDays(-1), Completed: true), new("나"),
            new("가", now.AddHours(2)), new("라", Pinned: true),
            new("마", now.AddDays(-1), Repeat: RepeatInterval.Weekly), new("나")
        ]
    };
    foreach (var (sort, descending, expected) in new (ItemSort, bool, int[])[]
    {
        (ItemSort.None, false, [0, 2, 3, 4, 5, 6, 1]),
        (ItemSort.Text, false, [3, 2, 6, 0, 4, 5, 1]),
        (ItemSort.Text, true, [5, 4, 0, 2, 6, 3, 1]),
        (ItemSort.Schedule, false, [5, 3, 0, 2, 4, 6, 1]),
        (ItemSort.Schedule, true, [0, 3, 5, 2, 4, 6, 1]),
        (ItemSort.Status, false, [5, 3, 4, 0, 2, 6, 1]),
        (ItemSort.Status, true, [0, 2, 6, 4, 3, 5, 1])
    })
        Assert(list.ListOrder(sort, descending, now).SequenceEqual(expected),
            $"The list should keep completed items last when sorted by {sort}, descending {descending}.");
    Assert(!loaded.ActiveItems(now.AddMinutes(10)).Any(item => item.Text == "가까운 일정"),
        "An appointment should disappear at its scheduled instant.");
    (loaded with { AlwaysOnTop = true, MoveLeftToRight = true, ShowCurrentDate = false }).Save(path);
    var updated = TickerState.Load(path);
    Assert(updated.AlwaysOnTop && updated.MoveLeftToRight && !updated.ShowCurrentDate &&
        !File.Exists(path + ".tmp"),
        "Saving a changed setting should replace the previous file.");

    (updated with { ShowInputLanguage = false }).Save(path);
    var hiddenInputLanguage = TickerState.Load(path);
    Assert(!hiddenInputLanguage.ShowInputLanguage && !hiddenInputLanguage.ShowCurrentDate &&
        hiddenInputLanguage.Items.SequenceEqual(state.Items),
        "Hiding input language should persist without affecting the other settings or items.");
    (hiddenInputLanguage with { ShowInputLanguage = true }).Save(path);
    Assert(TickerState.Load(path).ShowInputLanguage, "Turning input language back on should persist.");

    File.WriteAllText(path, """{"Items":[{"Text":"기존 메모"}],"AlwaysOnTop":true}""");
    var legacy = TickerState.Load(path);
    Assert(!legacy.MoveLeftToRight && legacy.AlwaysOnTop && legacy.Items.Single().Text == "기존 메모",
        "A file without a direction setting should use right-to-left motion and preserve existing data.");
    Assert(legacy.ShowInputLanguage, "Existing files should continue to show the input language.");
    Assert(legacy.FontSize == 15, "Existing files should use the original font size.");
    (legacy with { FontSize = 60 }).Save(path);
    Assert(TickerState.Load(path).FontSize == 60, "The maximum font size should survive a save and reload.");
    File.WriteAllText(path, """{"FontSize":61}""");
    Assert(TickerState.Load(path).FontSize == 15, "An out-of-range font size should use the default.");

    Assert(legacy.DeletedItems.Length == 0, "Existing files start with an empty deleted list.");

    var deleted = legacy.DeleteItem(0, now);
    deleted.Save(path);
    deleted = TickerState.Load(path);
    var entry = deleted.DeletedItems.Single();
    Assert(deleted.Items.Length == 0 && !deleted.ActiveItems(now).Any() && entry.Item == legacy.Items[0],
        "Deletion should move the item out of the ticker and persist the original.");
    var restored = deleted.RestoreItem(entry, entry.Item, now.AddDays(29));
    Assert(restored is not null && restored.Items.Single() == entry.Item && restored.DeletedItems.Length == 0,
        "Restoring should move the original back exactly once.");
    var edited = deleted.RestoreItem(entry, entry.Item with { Text = "다시 쓸 메모" }, now);
    Assert(edited?.Items.Single().Text == "다시 쓸 메모" && edited.DeletedItems.Length == 0,
        "An edited restore should save the new item and consume the original.");
    Assert(deleted.RestoreItem(entry, entry.Item, now.AddDays(30)) is null &&
        restored!.RestoreItem(entry, entry.Item, now) is null,
        "Expired and already restored entries must not be restored.");

    var many = new TickerState { Items = Enumerable.Range(0, 101).Select(i => new TickerItem(i.ToString())).ToArray() };
    for (int i = 0; i < 101; i++)
        many = many.DeleteItem(0, now.AddSeconds(i));
    Assert(many.DeletedItems.Length == 100 && many.DeletedItems[0].Item.Text == "100" &&
        many.DeletedItems[^1].Item.Text == "1" && many.PruneDeletedItems(now.AddDays(31)).DeletedItems.Length == 0,
        "Keep the newest 100 and prune entries at the retention limit.");
    var today = legacy.GetContent(evening);
    Assert(today.DateLabel == "11월 24일 火" && today.Labels.Single() == "기존 메모" &&
        today.NextRefresh == midnight, "The fixed date should be separate and refresh at midnight.");
    var tomorrow = new TickerState().GetContent(midnight);
    Assert(tomorrow.DateLabel == "11월 25일 水" && tomorrow.Labels.Length == 0,
        "The fixed date should roll over even when there are no items to scroll.");
    var earlierAppointment = new TickerState { Items = [new("일정", evening.AddSeconds(30))] };
    Assert(earlierAppointment.GetContent(evening).NextRefresh == evening.AddSeconds(30),
        "An earlier appointment still refreshes before midnight.");
    var hiddenDate = (legacy with { ShowCurrentDate = false }).GetContent(evening);
    Assert(hiddenDate.Labels.Single() == "기존 메모" && hiddenDate.DateLabel is null && hiddenDate.NextRefresh is null,
        "Turning off the date keeps items and skips the date timer.");
    Assert(legacy.Items.Single().Repeat == RepeatInterval.None, "Existing items should remain one-time items.");

    var repeatDue = now.AddHours(-1);
    var recurring = new TickerItem("반복 일정", repeatDue, Repeat: RepeatInterval.Daily);
    var repeating = new TickerState { Items = [recurring], ShowCurrentDate = false };
    var past = repeating.GetContent(now);
    Assert(past.Labels.Single().StartsWith("[지연]") && past.NextRefresh is null,
        "An overdue recurrence remains visible without rearming an elapsed deadline.");
    Assert(!repeating.GetContent(repeatDue.AddMinutes(-1)).Labels.Single().Contains("[지연]") &&
        repeating.GetContent(repeatDue.AddMinutes(-1)).NextRefresh == repeatDue,
        "A recurrence becomes overdue at its scheduled time.");
    var next = (recurring with { Completed = true }).AdvanceIfCompleted();
    Assert(next.DueAt!.Value.LocalDateTime == repeatDue.LocalDateTime.AddDays(1) && !next.Completed,
        "Completion advances the due time and reopens the next occurrence.");
    (repeating with { Items = [next] }).Save(path);
    Assert(TickerState.Load(path).Items.Single() == next, "The next recurrence persists.");

    var january = new DateTimeOffset(new DateTime(2027, 1, 31, 9, 0, 0, DateTimeKind.Local));
    var february = new TickerItem("월말", january, Completed: true, Repeat: RepeatInterval.Monthly)
        .AdvanceIfCompleted();
    var march = (february with { Completed = true }).AdvanceIfCompleted();
    Assert(february.DueAt!.Value.LocalDateTime.Day == 28 && march.DueAt!.Value.LocalDateTime.Day == 31,
        "A monthly recurrence should recover its original day after a short month.");

    var day = new DateOnly(2026, 11, 24);
    var allDay = new TickerItem("날짜만 있는 일정", DueDate: day);
    var allDayState = new TickerState { Items = [allDay], ShowCurrentDate = false };
    Assert(allDayState.GetContent(evening).Labels.Single() == "[임박] 11/24(火)  날짜만 있는 일정" &&
        allDayState.GetContent(evening).NextRefresh == midnight && !allDayState.ActiveItems(midnight).Any(),
        "A date-only appointment displays without a time and expires at the following midnight.");
    var soon = new TickerState { Items = [new("내일 일정", evening.AddHours(25))], ShowCurrentDate = false };
    Assert(soon.GetContent(evening).Urgency.Single() == TickerUrgency.None &&
        soon.GetContent(evening).NextRefresh == evening.AddHours(1) &&
        soon.GetContent(evening.AddHours(2)).Labels.Single().StartsWith("[임박]") &&
        soon.GetContent(evening.AddHours(2)).Urgency.Single() == TickerUrgency.Imminent,
        "A deadline becomes imminent 24 hours ahead and the ticker refreshes at that moment.");
    var daily = new TickerItem("매일 일정", evening.AddHours(2), Repeat: RepeatInterval.Daily);
    Assert(daily.UrgencyAt(evening) == TickerUrgency.None &&
        daily.UrgencyAt(evening.AddMinutes(90)) == TickerUrgency.Imminent &&
        daily.UrgencyAt(evening.AddHours(3)) == TickerUrgency.Overdue &&
        (daily with { Completed = true }).UrgencyAt(evening.AddMinutes(90)) == TickerUrgency.None,
        "A daily recurrence warns only in its last hour, and completed items never warn.");
    var decemberFirst = new DateTime(2026, 12, 1, 14, 0, 0, DateTimeKind.Local);
    Assert(TickerItem.FormatSchedule(null, DateOnly.FromDateTime(decemberFirst)) == "12/1(火)" &&
        TickerItem.FormatSchedule(new DateTimeOffset(decemberFirst), null) == "12/1(火) 14:00",
        "Date labels should include a slash and the weekday whether or not a time is present.");
    var repeatAllDay = allDay with { Repeat = RepeatInterval.Daily };
    var allDayRepeatState = allDayState with { Items = [repeatAllDay] };
    Assert(!repeatAllDay.IsOverdue(evening) &&
        allDayRepeatState.GetContent(midnight).Labels.Single().StartsWith("[지연]"),
        "A date-only recurrence becomes overdue at the end of its calendar day.");
    var advancedDay = (repeatAllDay with { Completed = true }).AdvanceIfCompleted();
    (allDayState with { Items = [advancedDay] }).Save(path);
    Assert(TickerState.Load(path).Items.Single() == advancedDay && advancedDay.DueDate == day.AddDays(1) &&
        advancedDay.DueAt is null && !advancedDay.Completed,
        "Completing and saving a date-only recurrence should keep it date-only.");

    File.WriteAllText(path, """{"Items":[null]}""");
    try
    {
        TickerState.Load(path);
        throw new InvalidOperationException("A damaged file should be rejected.");
    }
    catch (JsonException)
    {
        Assert(File.ReadAllText(path) == """{"Items":[null]}""", "Loading should preserve the damaged file.");
    }

    Assert(TickerFeed.Parse("﻿첫 공지").Single() == "첫 공지" && TickerFeed.Parse(" 첫 공지 \r\n\r\n# 메모\n둘째 공지").SequenceEqual(["첫 공지", "둘째 공지"]) &&
        TickerFeed.Parse(TickerFeed.Sample).Length == 2,
        "Feed lines should be trimmed, and blank and # lines skipped.");
    Assert(TickerFeed.Address("https://www.dropbox.com/scl/fi/abc/feed.txt?rlkey=k&dl=0")!.Query == "?rlkey=k&dl=1" &&
        TickerFeed.Address("https://www.dropbox.com/s/abc/feed.txt")!.Query == "?dl=1" &&
        TickerFeed.Address("https://www.dropbox.com/scl/fi/abc/feed.txt?rlkey=k&raw=1")!.Query == "?rlkey=k&dl=1" &&
        TickerFeed.Address("https://example.com/a.txt?dl=0")!.Query == "?dl=0" &&
        TickerFeed.Address("https://notdropbox.com/a.txt?dl=0")!.Query == "?dl=0" &&
        TickerFeed.Address("https://docs.google.com/document/d/1AbC-d_9/edit?usp=sharing")!.AbsoluteUri ==
            "https://docs.google.com/document/d/1AbC-d_9/export?format=txt" &&
        TickerFeed.Address("https://drive.google.com/file/d/1AbC-d_9/view?usp=drive_link")!.AbsoluteUri ==
            "https://drive.google.com/uc?export=download&id=1AbC-d_9" &&
        TickerFeed.Address("https://drive.google.com/open?id=1AbC-d_9")!.AbsoluteUri ==
            "https://drive.google.com/uc?export=download&id=1AbC-d_9" &&
        TickerFeed.Address("https://docs.google.com/spreadsheets/d/1AbC/edit")!.AbsolutePath == "/spreadsheets/d/1AbC/edit" &&
        TickerFeed.Address("ftp://example.com/a.txt") is null && TickerFeed.Address("http://example.com/a.txt") is null && TickerFeed.Address("feed.txt") is null,
        "Dropbox links should ask for the raw file, and only web or file addresses are accepted.");
    string feedPath = Path.Combine(directory.FullName, "feed.txt");
    File.WriteAllText(feedPath, "﻿공유 문구\n# 숨김\n");
    Assert(TickerFeed.Fetch(TickerFeed.Address(feedPath)!).Result.Single() == "공유 문구",
        "A local feed file with a byte order mark should be read.");
    File.WriteAllText(feedPath, new string('a', TickerFeed.MaxBytes));
    Assert(TickerFeed.Fetch(TickerFeed.Address(feedPath)!).Result.Single().Length == TickerFeed.MaxBytes,
        "A feed file of exactly 64KB should be read.");
    File.WriteAllText(feedPath, new string('a', TickerFeed.MaxBytes + 1));
    try
    {
        TickerFeed.Fetch(TickerFeed.Address(feedPath)!).Wait();
        throw new InvalidOperationException("A feed file over 64KB should be rejected.");
    }
    catch (AggregateException error) when (error.InnerException is IOException) { }
    var withFeed = (new TickerState { Items = [new("내 메모")], FeedSource = feedPath, ShowCurrentDate = false })
        with { FeedLines = ["공유 문구"] };
    Assert(withFeed.GetContent(now).Labels.SequenceEqual(["공유 문구", "내 메모"]),
        "Feed lines should scroll ahead of plain memos.");
    Assert((withFeed with { Content = TickerContent.FeedOnly }).GetContent(now).Labels.SequenceEqual(["공유 문구"]) &&
        (withFeed with { Content = TickerContent.ItemsOnly }).GetContent(now).Labels.SequenceEqual(["내 메모"]) &&
        (withFeed with { Content = (TickerContent)9 }).Content == TickerContent.Both,
        "The content setting should pick local items, feed lines, or both.");
    (withFeed with { Content = TickerContent.FeedOnly }).Save(path);
    Assert(TickerState.Load(path).Content == TickerContent.FeedOnly, "The content setting should be saved.");
    withFeed.Save(path);
    var reloaded = TickerState.Load(path);
    Assert(reloaded.FeedSource == feedPath && reloaded.FeedLines.Length == 0 && reloaded.Items.Length == 1,
        "Only the feed address is saved, never its lines.");

    Assert(reloaded.Language == UiLanguage.System &&
        (reloaded with { Language = (UiLanguage)9 }).Language == UiLanguage.System,
        "A missing or unknown language should follow Windows.");
    (reloaded with { Language = UiLanguage.English }).Save(path);
    Assert(TickerState.Load(path).Language == UiLanguage.English, "The language setting should be saved.");
    foreach (var (culture, english) in new[] { ("ko-KR", false), ("en-US", true), ("ja-JP", true) })
    {
        System.Globalization.CultureInfo.CurrentUICulture = new(culture);
        UiText.Use(UiLanguage.System);
        Assert(UiText.English == english, $"The default language is wrong for {culture}.");
    }
    UiText.Use(UiLanguage.Korean);
    Assert(UiText.RestartNotice(UiLanguage.English).StartsWith("Language saved") &&
        UiText.RestartNotice(UiLanguage.Korean).StartsWith("언어를"),
        "The restart notice should use the chosen language, not the current one.");
    UiText.Use(UiLanguage.English);
    var tuesday = new DateTimeOffset(new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Local));
    var translated = new TickerState { Items = [new("Memo", tuesday)] }.GetContent(tuesday.AddHours(-1));
    Assert(translated.Labels.Single() == "[Due soon] 12/1 (Tue) 14:30  Memo" && translated.DateLabel == "Tue, Dec 1" &&
        new TickerItem("Memo", Completed: true).Status == "Done" && TickerFeed.Parse(TickerFeed.Sample).Length == 2,
        "English labels should use English dates and warnings.");

    Console.WriteLine("Ticker state checks passed.");
}
finally
{
    directory.Delete(recursive: true);
}

static void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
