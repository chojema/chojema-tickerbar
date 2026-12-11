using System;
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

namespace ChojemaTickerBar;

internal sealed class App : Application
{
    private readonly string statePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Chojema TickerBar", "state.json");
    private TickerState state = new();
    private string[] feedLines = [];
    private readonly DispatcherTimer feedTimer = new() { Interval = TickerFeed.PollInterval };
    private TickerWindow? ticker;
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
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"일정과 메모를 읽을 수 없습니다.\n{statePath}\n\n{error.Message}",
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
                MessageBox.Show($"보관 기간이 지난 항목을 저장 파일에서 정리할 수 없습니다.\n\n{error.Message}",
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
        toggle = menu.Items.Add("티커 숨기기");
        toggle.Click += (_, _) => ToggleTicker();
        menu.Items.Add("일정과 메모 관리", null, (_, _) => OpenEditor());
        // Switching here keeps the editor's item list off a shared screen.
        var content = new Forms.ToolStripMenuItem("표시할 내용");
        string[] contentLabels = ["일정과 메모, 공유 문구 모두", "일정과 메모만", "공유 문구만"];
        foreach (var mode in Enum.GetValues<TickerContent>())
        {
            var option = new Forms.ToolStripMenuItem(contentLabels[(int)mode]) { Padding = new Forms.Padding(4, 6, 24, 6) };
            option.Click += (_, _) => SetContent(mode);
            content.DropDownItems.Add(option);
        }
        var contentDropDown = (Forms.ToolStripDropDownMenu)content.DropDown;
        contentDropDown.ShowImageMargin = false;
        contentDropDown.ShowCheckMargin = true;
        contentDropDown.Renderer = menu.Renderer;
        contentDropDown.Font = menu.Font;
        content.DropDownOpening += (_, _) =>
        {
            for (int index = 0; index < content.DropDownItems.Count; index++)
                ((Forms.ToolStripMenuItem)content.DropDownItems[index]).Checked = index == (int)state.Content;
        };
        menu.Items.Add(content);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => Shutdown());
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
            return "공유 문구를 사용하지 않습니다.";
        }

        string source = state.FeedSource;
        try
        {
            if (TickerFeed.Address(source) is not { } address)
                return "주소는 https:// 링크나 C:\\… 같은 파일 경로로 입력하세요.";
            var lines = await TickerFeed.Fetch(address);
            if (source == state.FeedSource)
                SetFeed(lines);
            return $"공유 문구 {lines.Length}줄을 불러왔습니다.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or
            UnauthorizedAccessException or TaskCanceledException)
        {
            return $"공유 문구를 불러올 수 없습니다. 15초 뒤 다시 시도합니다.\n{error.Message}";
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(state.FeedSource))
                feedTimer.Start();
        }
    }

    private void SetContent(TickerContent content)
    {
        if (content == state.Content)
            return;

        try
        {
            Save(state with { Content = content });
            editor?.Sync(state);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"표시할 내용을 저장할 수 없습니다.\n\n{error.Message}",
                "Chojema TickerBar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetFeed(string[] lines)
    {
        // Re-rendering restarts the scroll, so an unchanged file must leave the ticker alone.
        if (lines.SequenceEqual(feedLines))
            return;
        feedLines = lines;
        ticker?.Apply(state with { FeedLines = feedLines });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        feedTimer.Stop();
        tray?.Dispose();
        trayIcon?.Dispose();
        menu?.Dispose();
        base.OnExit(e);
    }

    private void ToggleTicker()
    {
        if (ticker is not null)
        {
            ticker.Close();
            return;
        }

        ticker = new TickerWindow();
        ticker.Apply(state with { FeedLines = feedLines });
        ticker.MouseDoubleClick += (_, click) =>
        {
            if (click.ChangedButton == System.Windows.Input.MouseButton.Left)
                OpenEditor();
        };
        ticker.Closed += (_, _) =>
        {
            ticker = null;
            toggle!.Text = "티커 표시";
        };
        toggle!.Text = "티커 숨기기";
        ticker.Show();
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
        editor.Closed += (_, _) => editor = null;
        editor.Show();
    }

    private void Save(TickerState updated)
    {
        updated.Save(statePath);
        if (updated.FeedSource != state.FeedSource)
            feedLines = [];
        state = updated;
        ticker?.Apply(updated with { FeedLines = feedLines });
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
