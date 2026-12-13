// Adapted from AIUsageWidget, Copyright (c) 2026 Chojema, MIT (see LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChojemaTickerBar;

internal sealed record UsageWindow(double UsedPercent, DateTimeOffset? ResetsAt)
{
    public double RemainingPercent => Math.Clamp(100.0 - UsedPercent, 0.0, 100.0);

    public bool HasExpired(DateTimeOffset now) => ResetsAt is { } r && r <= now;
}

/// <summary>A credit count returned by the service, separate from time-window quotas and currency.</summary>
internal sealed record CreditBalance(decimal? Balance, bool Unlimited = false);



/// <summary>
/// Maps a Codex app-server <c>RateLimitSnapshot</c> to the 5-hour and weekly windows.
/// The window meaning comes from <c>windowDurationMins</c>; primary and secondary are never assumed.
/// </summary>
internal static class CodexRateLimitParser
{
    private const int FiveHourMinutes = 5 * 60;
    private const int WeekMinutes = 7 * 24 * 60;

    public static (UsageWindow? FiveHour, UsageWindow? Weekly) Parse(JsonNode? snapshot)
    {
        UsageWindow? fiveHour = null;
        UsageWindow? weekly = null;
        if (snapshot is not JsonObject obj)
        {
            return (null, null);
        }

        foreach (string key in new[] { "primary", "secondary" })
        {
            if (obj[key] is not JsonObject window || ParseWindow(window) is not { } parsed)
            {
                continue;
            }

            long? minutes = window["windowDurationMins"] is JsonValue m && m.TryGetValue(out long value) ? value : null;
            switch (Classify(minutes))
            {
                case WindowKind.FiveHour:
                    fiveHour ??= parsed;
                    break;
                case WindowKind.Weekly:
                    weekly ??= parsed;
                    break;
            }
        }

        return (fiveHour, weekly);
    }

    public static CreditBalance? ParseCredits(JsonNode? snapshot)
    {
        if (snapshot is not JsonObject root || root["credits"] is not JsonObject credits)
        {
            return null;
        }
        if (credits["unlimited"] is JsonValue u && u.TryGetValue(out bool unlimited) && unlimited)
        {
            return new CreditBalance(null, Unlimited: true);
        }
        return credits["balance"] is JsonValue b && b.TryGetValue(out string? text) &&
               decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal balance) && balance >= 0
            ? new CreditBalance(balance)
            : null;
    }

    internal enum WindowKind { Unknown, FiveHour, Weekly }

    internal static WindowKind Classify(long? minutes) => minutes switch
    {
        null => WindowKind.Unknown,
        >= FiveHourMinutes - 60 and <= FiveHourMinutes + 60 => WindowKind.FiveHour,
        >= WeekMinutes - 24 * 60 and <= WeekMinutes + 24 * 60 => WindowKind.Weekly,
        _ => WindowKind.Unknown,
    };

    private static UsageWindow? ParseWindow(JsonObject window)
    {
        if (window["usedPercent"] is not JsonValue usedValue || !usedValue.TryGetValue(out double used))
        {
            return null;
        }

        DateTimeOffset? resetsAt = window["resetsAt"] is JsonValue r && r.TryGetValue(out long seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
        return new UsageWindow(used, resetsAt);
    }
}


/// <summary>One model group from Antigravity's <c>/usage</c> output, such as "Gemini Models".</summary>
internal sealed record AntigravityGroup(string Name, UsageWindow? FiveHour, UsageWindow? Weekly);

internal enum AntigravityParseStatus
{
    Ok,
    /// <summary>The output is not the answer of the read-only /usage command (for example an agent turn ran).</summary>
    Unsafe,
    /// <summary>The command ran but reported a failure.</summary>
    Failed,
    /// <summary>The output could not be understood.</summary>
    Malformed,
}

/// <summary>
/// Parses <c>agy -p /usage --output-format json</c>. Per the CLI release notes this answers without
/// starting an agent turn or spending quota; the output is accepted only when it proves exactly that.
/// </summary>
internal static class AntigravityUsageParser
{

    public static (AntigravityParseStatus Status, IReadOnlyList<AntigravityGroup> Groups) Parse(string output)
    {
        JsonObject? root = null;
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (JsonNode.Parse(line) is JsonObject obj && obj.ContainsKey("status"))
                {
                    root = obj;
                }
            }
            catch (JsonException)
            {
                // Ignore anything that is not the JSON result line.
            }
        }

        if (root is null)
        {
            return (AntigravityParseStatus.Malformed, []);
        }

        // Guard: reject any response where an agent turn ran, even if it failed.
        bool ranTurn = root["num_turns"] is JsonValue turns && turns.TryGetValue(out int count) && count > 0;
        if (ranTurn)
        {
            return (AntigravityParseStatus.Unsafe, []);
        }

        if (root["status"] is not JsonValue status || !status.TryGetValue(out string? s) || s != "SUCCESS")
        {
            return (AntigravityParseStatus.Failed, []);
        }

        // Guard: a real /usage answer never runs a turn and names the command.
        bool noTurn = root["num_turns"] is JsonValue zeroTurns && zeroTurns.TryGetValue(out int zeroCount) && zeroCount == 0;
        bool isUsage = root["command"]?["name"] is JsonValue name && name.TryGetValue(out string? n) && n == "usage";
        if (!noTurn || !isUsage)
        {
            return (AntigravityParseStatus.Unsafe, []);
        }

        if (root["command"]?["data"]?["groups"] is not JsonArray groups)
        {
            return (AntigravityParseStatus.Malformed, []);
        }

        var result = new List<AntigravityGroup>();
        foreach (JsonNode? groupNode in groups)
        {
            if (groupNode is not JsonObject group ||
                group["name"] is not JsonValue groupName || !groupName.TryGetValue(out string? title) ||
                string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            UsageWindow? fiveHour = null;
            UsageWindow? weekly = null;
            if (group["buckets"] is JsonArray buckets)
            {
                foreach (JsonNode? bucket in buckets)
                {
                    string? window = bucket?["window"] is JsonValue w && w.TryGetValue(out string? v) ? v : null;
                    UsageWindow? parsed = ParseBucket(bucket as JsonObject);
                    if (parsed is null)
                    {
                        continue;
                    }
                    if (window == "5h")
                    {
                        fiveHour ??= parsed;
                    }
                    else if (window == "weekly")
                    {
                        weekly ??= parsed;
                    }
                }
            }
            result.Add(new AntigravityGroup(title.Trim(), fiveHour, weekly));
        }

        return (AntigravityParseStatus.Ok, result);
    }

    /// <summary>The selected main group, else Gemini, else the first non-Argon group. Argon has its own section.</summary>
    /// <summary>Short form for the panel title: "Gemini Models" becomes "Gemini".</summary>
    public static string ShortName(string groupName)
    {
        string name = groupName.Trim();
        return name.EndsWith(" models", StringComparison.OrdinalIgnoreCase) ? name[..^" models".Length] : name;
    }

    private static UsageWindow? ParseBucket(JsonObject? bucket)
    {
        if (bucket?["remaining_fraction"] is not JsonValue f || !f.TryGetValue(out double fraction))
        {
            return null;
        }

        DateTimeOffset? resetsAt = bucket["reset_time"] is JsonValue r && r.TryGetValue(out string? text) &&
                                   DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                                       DateTimeStyles.AssumeUniversal, out DateTimeOffset time)
            ? time
            : null;
        return new UsageWindow((1.0 - Math.Clamp(fraction, 0.0, 1.0)) * 100.0, resetsAt);
    }
}


/// <summary>
/// The only data the bridge keeps: the two limit windows and when they were seen.
/// Nothing else from the Claude Code session (paths, model, transcript) is stored.
/// </summary>
internal sealed record ClaudeUsageRecord(UsageWindow? FiveHour, UsageWindow? Weekly, DateTimeOffset CapturedAt)
{
    public static ClaudeUsageRecord? FromJson(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject obj ||
                obj["capturedAt"] is not JsonValue c || !c.TryGetValue(out long captured))
            {
                return null;
            }
            return new ClaudeUsageRecord(
                WindowFromJson(obj["fiveHour"]),
                WindowFromJson(obj["sevenDay"]),
                DateTimeOffset.FromUnixTimeSeconds(captured));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static UsageWindow? WindowFromJson(JsonNode? node)
    {
        if (node is not JsonObject obj || obj["usedPercent"] is not JsonValue u || !u.TryGetValue(out double used))
        {
            return null;
        }
        DateTimeOffset? resetsAt = obj["resetsAt"] is JsonValue r && r.TryGetValue(out long s)
            ? DateTimeOffset.FromUnixTimeSeconds(s)
            : null;
        return new UsageWindow(used, resetsAt);
    }
}
