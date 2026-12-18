using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

internal enum RepeatInterval { None, Daily, Weekly, Monthly, Yearly }

internal enum TickerUrgency { None, Imminent, Overdue }

// Both stays first so saved files without the setting keep showing everything.
internal enum TickerContent { Both, ItemsOnly, FeedOnly }

// Names match SortMemberPath on the editor's list columns.
internal enum ItemSort { None, Text, Schedule, Status }

internal sealed record TickerItem(string Text, DateTimeOffset? DueAt = null, bool Pinned = false,
    bool Completed = false, RepeatInterval Repeat = RepeatInterval.None, int? RepeatDay = null,
    DateOnly? DueDate = null)
{
    [JsonIgnore]
    public string DisplayTime => FormatSchedule(DueAt, DueDate);

    public static string FormatSchedule(DateTimeOffset? time, DateOnly? day)
    {
        var localTime = time?.LocalDateTime;
        day ??= localTime is { } local ? DateOnly.FromDateTime(local) : null;
        if (day is not { } date)
            return "";

        string label = English
            ? date.ToString("M'/'d '('ddd')'", CultureInfo.InvariantCulture)
            : FormattableString.Invariant($"{date.Month}/{date.Day}({WeekdayHanja(date.DayOfWeek)})");
        return localTime is { } value ? label + " " + value.ToString("HH:mm", CultureInfo.InvariantCulture) : label;
    }

    public static char WeekdayHanja(DayOfWeek day) => "日月火水木金土"[(int)day];

    [JsonIgnore]
    public DateOnly? CalendarDate => DueDate ??
        (DueAt is { } due ? DateOnly.FromDateTime(due.LocalDateTime) : null);

    [JsonIgnore]
    public DateTimeOffset? Deadline
    {
        get
        {
            if (DueDate is not { } date)
                return DueAt;

            return date == DateOnly.MaxValue
                ? DateTimeOffset.MaxValue
                : new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
        }
    }

    [JsonIgnore]
    public TickerUrgency Urgency => UrgencyAt(DateTimeOffset.Now);

    [JsonIgnore]
    public string Status => Completed ? T("완료", "Done") : Urgency switch
    {
        TickerUrgency.Overdue => T("지연", "Overdue"),
        TickerUrgency.Imminent => T("임박", "Due soon"),
        _ => Pinned ? T("고정", "Pinned") : ""
    };

    [JsonIgnore]
    public string RepeatLabel => Repeat switch
    {
        RepeatInterval.Daily => T("매일", "Daily"),
        RepeatInterval.Weekly => T("매주", "Weekly"),
        RepeatInterval.Monthly => T("매월", "Monthly"),
        RepeatInterval.Yearly => T("매년", "Yearly"),
        _ => ""
    };

    public bool IsOverdue(DateTimeOffset now) =>
        Repeat != RepeatInterval.None && !Completed && Deadline <= now;

    // A daily item is always within 24 hours of its next deadline, so it warns only in the last hour.
    [JsonIgnore]
    public TimeSpan ImminentWindow => TimeSpan.FromHours(Repeat == RepeatInterval.Daily ? 1 : 24);

    public TickerUrgency UrgencyAt(DateTimeOffset now) =>
        IsOverdue(now) ? TickerUrgency.Overdue :
        !Completed && Deadline is { } deadline && deadline > now && deadline - now <= ImminentWindow
            ? TickerUrgency.Imminent : TickerUrgency.None;

    public TickerItem AdvanceIfCompleted()
    {
        if (!Completed || Repeat == RepeatInterval.None ||
            (DueDate?.ToDateTime(TimeOnly.MinValue) ?? DueAt?.LocalDateTime) is not { } time)
            return this;

        var next = Repeat switch
        {
            RepeatInterval.Daily => time.AddDays(1),
            RepeatInterval.Weekly => time.AddDays(7),
            RepeatInterval.Monthly => time.AddMonths(1),
            RepeatInterval.Yearly => time.AddYears(1),
            _ => throw new ArgumentOutOfRangeException(nameof(Repeat))
        };
        int? repeatDay = null;
        if (Repeat is RepeatInterval.Monthly or RepeatInterval.Yearly)
        {
            repeatDay = RepeatDay ?? time.Day;
            int day = Math.Min(repeatDay.Value, DateTime.DaysInMonth(next.Year, next.Month));
            next = next.AddDays(day - next.Day);
        }

        var advanced = this with { Completed = false, RepeatDay = repeatDay };
        return DueDate is not null
            ? advanced with { DueDate = DateOnly.FromDateTime(next) }
            : advanced with { DueAt = new DateTimeOffset(next) };
    }
}

internal sealed record DeletedTickerItem(TickerItem Item, DateTimeOffset DeletedAt)
{
    [JsonIgnore]
    public DateTime DeletedLocalTime => DeletedAt.LocalDateTime;
}

internal sealed record TickerState
{
    public const int MinFontSize = 12;
    public const int DefaultFontSize = 15;
    public const int MaxFontSize = 60;

    public TickerItem[] Items { get; init; } = [];
    public DeletedTickerItem[] DeletedItems { get; init; } = [];
    public bool AlwaysOnTop { get; init; }
    public bool AtBottom { get; init; }
    public bool MoveLeftToRight { get; init; }
    public bool ShowCurrentDate { get; init; } = true;
    public bool ShowInputLanguage { get; init; } = true;
    public int FontSize
    {
        get;
        init => field = value is >= MinFontSize and <= MaxFontSize ? value : DefaultFontSize;
    } = DefaultFontSize;
    public const string AllMonitors = "*";
    public const char MonitorSeparator = ';';

    // null follows the main display; AllMonitors or device names joined by MonitorSeparator select several.
    public string? Monitor { get; init; }

    // Connected device names to show the ticker on, in connection order; falls back to the main display.
    public static string[] TargetMonitors(string? monitor, string[] connected, string primary)
    {
        if (monitor == AllMonitors && connected.Length > 0)
            return connected;
        var chosen = monitor?.Split(MonitorSeparator) ?? [];
        var targets = connected.Where(chosen.Contains).ToArray();
        return targets.Length > 0 ? targets : [primary];
    }

    public AiOptions Ai { get; init => field = value ?? new(); } = new();

    [JsonIgnore]
    public UsageLine[] AiLines { get; init; } = [];

    public string? FeedSource { get; init; }
    public UiLanguage Language
    {
        get;
        init => field = Enum.IsDefined(value) ? value : UiLanguage.System;
    }
    public TickerContent Content
    {
        get;
        init => field = Enum.IsDefined(value) ? value : TickerContent.Both;
    }

    // Lines from FeedSource: shown on the ticker only, never saved with the local items.
    [JsonIgnore]
    public string[] FeedLines { get; init; } = [];

    public TickerState WithSettingsFrom(TickerState source) =>
        source with { Items = Items, DeletedItems = DeletedItems };

    public TickerState PruneDeletedItems(DateTimeOffset now)
    {
        var retained = DeletedItems
            .Where(entry => entry.DeletedAt > now.AddDays(-30))
            .OrderByDescending(entry => entry.DeletedAt)
            .Take(100)
            .ToArray();
        return retained.SequenceEqual(DeletedItems) ? this : this with { DeletedItems = retained };
    }

    public TickerState DeleteItem(int index, DateTimeOffset now)
    {
        var updated = this with
        {
            Items = Items.Where((_, itemIndex) => itemIndex != index).ToArray(),
            DeletedItems = [new(Items[index], now), .. DeletedItems]
        };
        return updated.PruneDeletedItems(now);
    }

    public TickerState? RestoreItem(DeletedTickerItem entry, TickerItem item, DateTimeOffset now)
    {
        var retained = PruneDeletedItems(now);
        if (!retained.DeletedItems.Any(candidate => ReferenceEquals(candidate, entry)))
            return null;

        return retained with
        {
            Items = [.. Items, item],
            DeletedItems = retained.DeletedItems.Where(candidate => !ReferenceEquals(candidate, entry)).ToArray()
        };
    }

    // Positions in Items in display order: completed items stay last, and undated items follow scheduled ones.
    public int[] ListOrder(ItemSort sort, bool descending, DateTimeOffset now)
    {
        var order = Enumerable.Range(0, Items.Length).OrderBy(index => Items[index].Completed);
        return (sort switch
        {
            ItemSort.Text => By(order, item => item.Text, StringComparer.CurrentCulture),
            ItemSort.Schedule => By(order.ThenBy(index => Items[index].Deadline is null), item => item.Deadline),
            ItemSort.Status => By(order, item => item.UrgencyAt(now) switch
            {
                TickerUrgency.Overdue => 0,
                TickerUrgency.Imminent => 1,
                _ => item.Pinned ? 2 : 3
            }),
            _ => order
        }).ToArray();

        IOrderedEnumerable<int> By<T>(IOrderedEnumerable<int> source, Func<TickerItem, T> key,
            IComparer<T>? comparer = null) => descending
                ? source.ThenByDescending(index => key(Items[index]), comparer)
                : source.ThenBy(index => key(Items[index]), comparer);
    }

    public IEnumerable<TickerItem> ActiveItems(DateTimeOffset now) =>
        (Ai.OnlyEnabled || Content == TickerContent.FeedOnly ? [] : Items)
        .Concat((Ai.OnlyEnabled || Content == TickerContent.ItemsOnly ? [] : FeedLines).Concat(Ai.Enabled ? AiLines.Select(line => line.Text) : []).Select(line => new TickerItem(line, Pinned: true)))
        .Where(item => !item.Completed &&
            (item.Deadline is not { } deadline || deadline > now || item.Repeat != RepeatInterval.None))
        .OrderBy(item => item.IsOverdue(now) ? 0 : item.CalendarDate is not null ? 2 : item.Pinned ? 1 : 3)
        .ThenBy(item => item.Deadline);

    public (string[] Labels, string? DateLabel, DateTimeOffset? NextRefresh, TickerUrgency[] Urgency)
        GetContent(DateTimeOffset now)
    {
        var items = ActiveItems(now).ToArray();
        var urgency = items.Select(item => item.UrgencyAt(now)).ToArray();
        var labels = items.Select((item, index) =>
        {
            string schedule = item.DisplayTime;
            string label = schedule.Length == 0 ? item.Text : $"{schedule}  {item.Text}";
            return urgency[index] switch
            {
                TickerUrgency.Overdue => T($"[지연] {label}", $"[Overdue] {label}"),
                TickerUrgency.Imminent => T($"[임박] {label}", $"[Due soon] {label}"),
                _ => label
            };
        });
        var nextRefresh = items
            .SelectMany(item => item.Deadline is { } deadline && deadline > now
                ? new[] { deadline, deadline - item.ImminentWindow } : [])
            .Where(time => time > now)
            .Select(time => (DateTimeOffset?)time).Min();
        string? dateLabel = null;
        if (ShowCurrentDate)
        {
            var localTime = now.LocalDateTime;
            dateLabel = English
                ? localTime.ToString("ddd, MMM d", CultureInfo.InvariantCulture)
                : FormattableString.Invariant($"{localTime.Month}월 {localTime.Day}일 {TickerItem.WeekdayHanja(localTime.DayOfWeek)}");
            var midnight = new DateTimeOffset(localTime.Date.AddDays(1));
            if (nextRefresh is null || midnight < nextRefresh.Value)
                nextRefresh = midnight;
        }

        return (labels.ToArray(), dateLabel, nextRefresh, urgency);
    }

    public static TickerState Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        var state = JsonSerializer.Deserialize<TickerState>(file);
        if (state is null || state.Items is null || state.Items.Any(IsInvalidItem) ||
            state.DeletedItems is null || state.DeletedItems.Any(entry =>
                entry is null || entry.DeletedAt == default || IsInvalidItem(entry.Item)))
        {
            throw new JsonException(T("일정과 메모 파일의 형식이 올바르지 않습니다.", "The data file is not in the expected format."));
        }

        return state;
    }

    private static bool IsInvalidItem(TickerItem? item) =>
        item is null || string.IsNullOrWhiteSpace(item.Text) || !Enum.IsDefined(item.Repeat) ||
        (item.Repeat != RepeatInterval.None && item.CalendarDate is null) ||
        (item.DueAt is not null && item.DueDate is not null) || item.RepeatDay is < 1 or > 31;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporaryPath = path + ".tmp";
        using (FileStream file = File.Create(temporaryPath))
        {
            JsonSerializer.Serialize(file, this);
            file.Flush(flushToDisk: true);
        }

        File.Move(temporaryPath, path, overwrite: true);
    }
}
