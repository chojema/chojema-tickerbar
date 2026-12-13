using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

internal enum ServiceDisplay { Icon, IconAndName, Name }

internal sealed record AiOptions(bool Enabled = false, bool Codex = true, bool Claude = true,
    bool Antigravity = true, bool Used = false, bool Reset = false, bool Only = false,
    bool Gemini = true, bool ClaudeGpt = true, ServiceDisplay Display = ServiceDisplay.Icon)
{
    public ServiceDisplay Display { get; init; } = Enum.IsDefined(Display) ? Display : ServiceDisplay.Icon;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool OnlyEnabled => Enabled && Only;

    public bool Includes(string? group)
    {
        if (group is null) return true;
        if (!Antigravity) return false;
        if (group.StartsWith("Gemini", StringComparison.OrdinalIgnoreCase)) return Gemini;
        if (group.StartsWith("Claude", StringComparison.OrdinalIgnoreCase) ||
            group.StartsWith("GPT", StringComparison.OrdinalIgnoreCase)) return ClaudeGpt;
        return Gemini && ClaudeGpt;
    }
}

internal readonly record struct Gauge(int Offset, double Remaining);
internal sealed record UsageLine(string Text, Gauge? Five = null, Gauge? Week = null,
    string? Service = null, ServiceDisplay Display = ServiceDisplay.IconAndName);

internal sealed record Usage(string Name, UsageWindow? Five, UsageWindow? Week, CreditBalance? Credits = null, string? Group = null)
{
    public UsageLine? Format(AiOptions options, DateTimeOffset now)
    {
        var text = new StringBuilder(Name);
        void Append(string part) => text.Append(text.Length == Name.Length ? "  " : "  /  ").Append(part);
        Gauge? Add(string label, UsageWindow? window, bool fiveHour)
        {
            if (window is null || window.HasExpired(now) || !double.IsFinite(window.UsedPercent)) return null;
            var percent = options.Used ? Math.Clamp(window.UsedPercent, 0, 100) : window.RemainingPercent;
            var mode = options.Used ? T("사용", "used") : T("남음", "left");
            string reset = "";
            if (options.Reset && window.ResetsAt is { } time)
            {
                var local = time.LocalDateTime;
                var left = time - now;
                string prefix = fiveHour
                    ? (local.Date > now.LocalDateTime.Date ? T("내일 ", "tomorrow ") : "")
                    : T($"{TickerItem.WeekdayHanja(local.DayOfWeek)} ", FormattableString.Invariant($"{local:ddd} "));
                string when = prefix + FormattableString.Invariant($"{local:HH:mm}");
                if (!fiveHour && left > TimeSpan.FromDays(1))
                    reset = T($"({when} 초기화/{left.Days}일 {left.Hours}시간 후)",
                        $" ({when} reset/in {left.Days}d {left.Hours}h)");
                else
                {
                    int minutes = (int)Math.Ceiling(left.TotalMinutes);
                    reset = T($"({when} 초기화/{minutes / 60}시간 {minutes % 60}분 후)",
                        $" ({when} reset/in {minutes / 60}h {minutes % 60}m)");
                }
            }
            Append(label + " ");
            var gauge = new Gauge(text.Length, window.RemainingPercent);
            text.Append($"{percent:0.#}% {mode}{reset}");
            return gauge;
        }
        var five = Add(T("5시간", "5h"), Five, fiveHour: true);
        var week = Add(T("주간", "Weekly"), Week, fiveHour: false);
        if (Credits?.Unlimited == true) Append(T("크레딧 무제한", "Unlimited credits"));
        else if (Credits?.Balance is decimal balance) Append(T($"크레딧 {balance}", $"{balance} credits"));
        return text.Length == Name.Length ? null : new UsageLine(text.ToString(), five, week);
    }
}

internal sealed class AiUsage(Action changed)
{
    private readonly Dictionary<string, CancellationTokenSource> active = new();
    private readonly Dictionary<string, Usage[]> results = new();
    private volatile bool halted;
    public UsageLine[] Lines { get; private set; } = [];
    public UsageLine[] Status { get; private set; } = [];

    public void Configure(AiOptions options)
    {
        Set("Codex", options.Enabled && options.Codex);
        Set("Claude Code", options.Enabled && options.Claude);
        Set("Antigravity", options.Enabled && options.Antigravity);
        Update(options);

        void Set(string service, bool on)
        {
            if (on && !active.ContainsKey(service))
            {
                var source = new CancellationTokenSource();
                active.Add(service, source);
                _ = Poll(service, source.Token);
            }
            else if (!on && active.Remove(service, out var old))
            {
                old.Cancel();
                old.Dispose();
                results.Remove(service);
            }
        }
    }

    private AiOptions settings = new();
    public DateTimeOffset? NextCountdown { get; private set; }

    public void RefreshCountdown()
    {
        Update(settings);
        changed();
    }

    private void Update(AiOptions options)
    {
        settings = options;
        var now = DateTimeOffset.Now;
        NextCountdown = null;

        void Schedule(DateTimeOffset? time, bool weekly)
        {
            if (time is not { } reset || reset <= now) return;
            var left = reset - now;
            // Whole hours drop just after the hour boundary. Minutes round up.
            long ticks = left.Ticks % TimeSpan.TicksPerMinute;
            if (weekly && left > TimeSpan.FromDays(1))
                ticks = left.Ticks % TimeSpan.TicksPerHour + 1;
            var next = now.AddTicks(ticks == 0 ? TimeSpan.TicksPerMinute : ticks);
            if (NextCountdown is null || next < NextCountdown) NextCountdown = next;
        }

        var lines = new List<UsageLine>();
        var status = new List<UsageLine>();
        foreach (string name in new[] { "Codex", "Claude Code", "Antigravity" })
        {
            if (!active.ContainsKey(name)) continue;
            if (!results.TryGetValue(name, out var data))
            {
                status.Add(new(name + T(" 조회 중…", " loading…"), Service: name));
                continue;
            }
            int before = lines.Count;
            foreach (var usage in data)
            {
                if (!options.Includes(usage.Group) || usage.Format(options, now) is not { } line) continue;
                status.Add(line with { Service = name });
                lines.Add(line with { Service = name, Display = options.Display });
                if (options.Reset)
                {
                    if (line.Five != null) Schedule(usage.Five?.ResetsAt, weekly: false);
                    if (line.Week != null) Schedule(usage.Week?.ResetsAt, weekly: true);
                }
            }
            if (lines.Count == before) status.Add(new(name + (name == "Antigravity" && halted
                ? T(" 응답 형식이 달라 조회를 중단했습니다.", " unexpected response, polling stopped.")
                : T(" 사용량 정보 없음", " usage unavailable")), Service: name));
        }
        Status = status.ToArray();
        Lines = lines.ToArray();
    }

    internal static TimeSpan PollInterval(string service) =>
        service == "Claude Code" ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(1);

    private async Task Poll(string service, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                Usage[] data;
                try
                {
                    data = await Task.Run(() => Read(service, token), token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                    or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException
                    or OperationCanceledException or FormatException or OverflowException)
                {
                    data = [];
                }
                if (token.IsCancellationRequested) return;
                results[service] = data;
                RefreshCountdown();
                if (service == "Antigravity" && halted) return;
                await Task.Delay(PollInterval(service), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task<Usage[]> Read(string service, CancellationToken stop)
    {
        if (service == "Claude Code")
        {
            string dir = Environment.GetEnvironmentVariable("AIUSAGEWIDGET_DATA_DIR") is { Length: > 0 } custom
                ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AIUsageWidget");
            var file = new FileInfo(Path.Combine(dir, "claude-usage.json"));
            if (!file.Exists || file.Length > 65536) return [];
            var record = ClaudeUsageRecord.FromJson(await File.ReadAllTextAsync(file.FullName, stop));
            return record is null ? [] : [new(service, record.FiveHour, record.Weekly)];
        }

        bool codex = service == "Codex";
        if (!codex && halted) return [];
        string command = codex ? "codex" : "agy";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        string? path = dirs.Select(d => d.Trim('"')).Where(Path.IsPathFullyQualified)
            .SelectMany(d => new[] { ".exe", ".cmd", ".bat" }.Select(ext => Path.Combine(d, command + ext)))
            .FirstOrDefault(File.Exists);
        if (path is null) return [];
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
        };
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            start.ArgumentList.Add("/d");
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add(command + Path.GetExtension(path));
            start.WorkingDirectory = Path.GetDirectoryName(path)!;
        }
        if (!codex) start.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        foreach (string arg in codex ? new[] { "app-server" } : ["-p", "/usage", "--output-format", "json"])
            start.ArgumentList.Add(arg);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException();
        using var cancellation = token.Register(StopProcess);
        void StopProcess()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        try
        {
            _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            if (codex)
            {
                var input = process.StandardInput;
                input.AutoFlush = true;
                await input.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"chojema_tickerbar","title":"Chojema TickerBar","version":"1.0"}}}""");
                await Reply(1);
                await input.WriteLineAsync("""{"method":"initialized","params":{}}""");
                await input.WriteLineAsync("""{"id":2,"method":"account/rateLimits/read","params":{"excludeResetCreditDetails":true}}""");
                var limits = (await Reply(2))["rateLimits"];
                var (five, week) = CodexRateLimitParser.Parse(limits);
                return [new(service, five, week, CodexRateLimitParser.ParseCredits(limits))];
            }
            process.StandardInput.Close();
            var (status, groups) = AntigravityUsageParser.Parse(await process.StandardOutput.ReadToEndAsync(token));
            if (status == AntigravityParseStatus.Unsafe) halted = true;
            return groups.Select(g => new Usage("Antigravity " + AntigravityUsageParser.ShortName(g.Name),
                g.FiveHour, g.Weekly, Group: g.Name)).ToArray();

            async Task<JsonNode> Reply(int id)
            {
                while (await process.StandardOutput.ReadLineAsync(token) is string line)
                {
                    if (JsonNode.Parse(line) is JsonObject obj && obj["id"] is JsonValue v &&
                        v.TryGetValue<int>(out var n) && n == id)
                        return obj["result"] ?? throw new IOException();
                }
                throw new EndOfStreamException();
            }
        }
        finally
        {
            StopProcess();
        }
    }
}
