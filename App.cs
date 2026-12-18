using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

internal sealed class App : Application
{
    private readonly string statePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Chojema TickerBar", "state.json");
    private TickerState state = new();
    private readonly AiUsage ai;
    private UsageLine[] aiLines = [];

    private readonly DispatcherTimer countdown = new();

    public App()
    {
        ai = new AiUsage(UsageChanged);
        countdown.Tick += (_, _) => ai.RefreshCountdown();
    }

    private void ScheduleCountdown()
    {
        countdown.Stop();
        if (ai.NextCountdown is not { } next) return;
        countdown.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling((next - DateTimeOffset.Now).TotalMilliseconds)));
        countdown.Start();
    }

    private void UsageChanged()
    {
        ScheduleCountdown();
        editor?.ShowUsage(ai.Status);
        if (aiLines.SequenceEqual(ai.Lines)) return;
        aiLines = ai.Lines;
        ApplyTickers();
    }

    private TickerState DisplayState => state with { FeedLines = feedLines, AiLines = aiLines };
    private string[] feedLines = [];
    private readonly DispatcherTimer feedTimer = new() { Interval = TickerFeed.PollInterval };
    private readonly Dictionary<string, TickerWindow> tickers = [];
    private bool tickerShown;
    private bool retiringTickers;
    private EditorWindow? editor;
    private Forms.ContextMenuStrip? menu;
    private Forms.ToolStripItem? toggle;
    private Forms.NotifyIcon? tray;
    private Icon? trayIcon;

    [STAThread]
    private static int Main()
    {
        using var instance = new Mutex(initiallyOwned: false, @"Local\ChojemaTickerBar");
        try
        {
            if (!instance.WaitOne(0))
                return 0;
        }
        catch (AbandonedMutexException) { }

        try
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            return app.Run();
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            state = TickerState.Load(statePath);
            Use(state.Language);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(T($"일정과 메모를 읽을 수 없습니다.\n{statePath}\n\n{error.Message}", $"Cannot read your appointments and notes.\n{statePath}\n\n{error.Message}"),
                "Chojema TickerBar", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var retained = state.PruneDeletedItems(DateTimeOffset.UtcNow);
        if (!ReferenceEquals(retained, state))
        {
            state = retained;
            try
            {
                state.Save(statePath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(T($"보관 기간이 지난 항목을 저장 파일에서 정리할 수 없습니다.\n\n{error.Message}", $"Cannot remove expired deleted items from the data file.\n\n{error.Message}"),
                    "Chojema TickerBar", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        menu = new Forms.ContextMenuStrip
        {
            Font = new Font("Segoe UI", 10f),
            ShowImageMargin = false,
            Padding = new Forms.Padding(4),
            Renderer = new Forms.ToolStripProfessionalRenderer(new FlatMenuColors()) { RoundedEdges = false }
        };
        toggle = menu.Items.Add(T("티커 숨기기", "Hide ticker"));
        toggle.Click += (_, _) => ToggleTicker();
        menu.Items.Add(T("일정과 메모 관리", "Manage appointments and notes"), null, (_, _) => OpenEditor());
        // Switching here keeps the editor's item list off a shared screen.
        AddChoices(menu, T("표시할 내용", "Content"),
            [T("일정과 메모, 공유 문구 모두", "Items and shared messages"), T("일정과 메모만", "Items only"),
                T("공유 문구만", "Shared messages only")],
            () => (int)state.Content, choice => SetContent((TickerContent)choice));
        // Always in both languages: someone who cannot read the current one must still find it.
        AddChoices(menu, "언어(Language)", ["Windows 설정 따르기(Follow Windows)", "한국어", "English"],
            () => (int)state.Language, choice => SetLanguage((UiLanguage)choice));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(T("종료", "Exit"), null, (_, _) => Shutdown());
        foreach (Forms.ToolStripItem item in menu.Items)
            item.Padding = new Forms.Padding(10, 6, 24, 6);
        using var iconStream = GetResourceStream(
            new Uri("/ChojemaTickerBar;component/Assets/TickerBar.ico", UriKind.Relative)).Stream;
        trayIcon = new Icon(iconStream, Forms.SystemInformation.SmallIconSize);
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon,
            Text = "Chojema TickerBar",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseDoubleClick += (_, click) =>
        {
            if (click.Button == Forms.MouseButtons.Left)
                OpenEditor();
        };

        ai.Configure(state.Ai);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        ToggleTicker();
        feedTimer.Tick += async (_, _) => await RefreshFeed();
        _ = RefreshFeed();
    }

    // Returns a status line for the editor; on failure the last good lines stay on screen.
    private async Task<string> RefreshFeed()
    {
        feedTimer.Stop();
        if (string.IsNullOrWhiteSpace(state.FeedSource))
        {
            SetFeed([]);
            return T("공유 문구를 사용하지 않습니다.", "Shared messages are off.");
        }

        string source = state.FeedSource;
        try
        {
            if (TickerFeed.Address(source) is not { } address)
                return T("주소는 https:// 링크나 C:\\… 같은 파일 경로로 입력하세요.", "Enter an https:// link or a file path such as C:\\…");
            var lines = await TickerFeed.Fetch(address);
            if (source == state.FeedSource)
                SetFeed(lines);
            return T($"공유 문구 {lines.Length}줄을 불러왔습니다.", $"Shared messages loaded: {lines.Length}");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or
            UnauthorizedAccessException or TaskCanceledException)
        {
            return T($"공유 문구를 불러올 수 없습니다. 15초 뒤 다시 시도합니다.\n{error.Message}", $"Cannot load the shared messages. Trying again in 15 seconds.\n{error.Message}");
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(state.FeedSource))
                feedTimer.Start();
        }
    }

    private static void AddChoices(Forms.ContextMenuStrip menu, string title, string[] labels,
        Func<int> current, Action<int> choose)
    {
        var parent = new Forms.ToolStripMenuItem(title);
        for (int index = 0; index < labels.Length; index++)
        {
            int choice = index;
            var option = new Forms.ToolStripMenuItem(labels[index]) { Padding = new Forms.Padding(4, 6, 24, 6) };
            option.Click += (_, _) => choose(choice);
            parent.DropDownItems.Add(option);
        }
        var dropDown = (Forms.ToolStripDropDownMenu)parent.DropDown;
        dropDown.ShowImageMargin = false;
        dropDown.ShowCheckMargin = true;
        dropDown.Renderer = menu.Renderer;
        dropDown.Font = menu.Font;
        parent.DropDownOpening += (_, _) =>
        {
            for (int index = 0; index < parent.DropDownItems.Count; index++)
                ((Forms.ToolStripMenuItem)parent.DropDownItems[index]).Checked = index == current();
        };
        menu.Items.Add(parent);
    }

    private void SetContent(TickerContent content)
    {
        if (content != state.Content)
            SaveFromMenu(state with { Content = content });
    }

    private void SetLanguage(UiLanguage language)
    {
        if (language != state.Language && SaveFromMenu(state with { Language = language }))
            MessageBox.Show(RestartNotice(language), "Chojema TickerBar", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private bool SaveFromMenu(TickerState updated)
    {
        try
        {
            Save(updated);
            editor?.Sync(state);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(T($"설정을 저장할 수 없습니다.\n\n{error.Message}", $"Cannot save the setting.\n\n{error.Message}"),
                "Chojema TickerBar", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void SetFeed(string[] lines)
    {
        // Re-rendering restarts the scroll, so an unchanged file must leave the ticker alone.
        if (lines.SequenceEqual(feedLines))
            return;
        feedLines = lines;
        ApplyTickers();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        countdown.Stop();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        ai.Configure(new());
        feedTimer.Stop();
        tray?.Dispose();
        trayIcon?.Dispose();
        menu?.Dispose();
        base.OnExit(e);
    }

    private void ToggleTicker()
    {
        tickerShown = !tickerShown;
        toggle!.Text = tickerShown ? T("티커 숨기기", "Hide ticker") : T("티커 표시", "Show ticker");
        if (tickerShown)
            ApplyTickers();
        else
            RetireTickers(tickers.Keys);
    }

    // Plugging in or removing a display changes which windows "all displays" needs.
    private void DisplaysChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ApplyTickers);

    // Keeps one ticker window on each selected display and passes them the current state.
    private void ApplyTickers()
    {
        if (!tickerShown)
            return;

        var targets = TickerState.TargetMonitors(state.Monitor,
            Forms.Screen.AllScreens.Select(screen => screen.DeviceName).ToArray(),
            Forms.Screen.PrimaryScreen?.DeviceName ?? "");
        RetireTickers(tickers.Keys.Except(targets));
        var display = DisplayState;
        foreach (string name in targets)
        {
            if (tickers.TryGetValue(name, out var ticker))
            {
                ticker.Apply(display);
                continue;
            }

            ticker = new TickerWindow(name);
            ticker.Apply(display);
            ticker.MouseDoubleClick += (_, click) =>
            {
                if (click.ChangedButton == System.Windows.Input.MouseButton.Left)
                    OpenEditor();
            };
            ticker.Closed += (_, _) =>
            {
                tickers.Remove(name);
                // A window closed by Windows rather than by the app hides the whole ticker, as before.
                if (!retiringTickers && tickerShown)
                    ToggleTicker();
            };
            tickers[name] = ticker;
            ticker.Show();
        }
    }

    private void RetireTickers(IEnumerable<string> names)
    {
        retiringTickers = true;
        foreach (string name in names.ToArray())
            tickers[name].Close();
        retiringTickers = false;
    }

    private void OpenEditor()
    {
        if (editor is not null)
        {
            if (editor.WindowState == WindowState.Minimized)
                editor.WindowState = WindowState.Normal;
            editor.Activate();
            return;
        }

        editor = new EditorWindow(state, Save, RefreshFeed);
        editor.ShowUsage(ai.Status);
        editor.Closed += (_, _) => editor = null;
        editor.Show();
    }

    private void Save(TickerState updated)
    {
        updated.Save(statePath);
        if (updated.FeedSource != state.FeedSource)
            feedLines = [];
        if (state.Ai != updated.Ai)
        {
            ai.Configure(updated.Ai);
            ScheduleCountdown();
            aiLines = ai.Lines;
            editor?.ShowUsage(ai.Status);
        }
        state = updated;
        ApplyTickers();
    }

    // shortcut: light colours only, the tray menu does not follow Windows dark mode.
    private sealed class FlatMenuColors : Forms.ProfessionalColorTable
    {
        private static readonly Color Surface = Color.FromArgb(249, 249, 249);
        private static readonly Color Hover = Color.FromArgb(234, 234, 234);
        private static readonly Color Line = Color.FromArgb(222, 222, 222);
        public override Color ToolStripDropDownBackground => Surface;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
    }
}
