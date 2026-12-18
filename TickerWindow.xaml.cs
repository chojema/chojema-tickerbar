using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ChojemaTickerBar;

public partial class TickerWindow : Window
{
    private sealed record TapeLabel(string Text, UsageLine? Usage);
    private const double ScrollSpeed = 52;
    private const int MinBarHeight = 36;
    private const int NoActivateOrReorder = 0x0010 | 0x0004;
    private readonly DispatcherTimer refreshTimer = new();
    private readonly DispatcherTimer inputTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(350)
    };
    private TickerState state = new();
    private AnimationClock? scroll;
    private double period;
    private double cycleWidth;
    private bool movingRight;
    private string[] labels = [];
    private TickerUrgency[] urgencies = [];
    private readonly string deviceName;

    public TickerWindow(string deviceName)
    {
        this.deviceName = deviceName;
        InitializeComponent();
        refreshTimer.Tick += (_, _) => RefreshContent();
        inputTimer.Tick += (_, _) => RefreshInputMode();
        Loaded += (_, _) =>
        {
            RefreshContent();
            UpdateInputTimer();
        };
        MouseEnter += (_, _) => scroll?.Controller?.Pause();
        MouseLeave += (_, _) => scroll?.Controller?.Resume();
    }

    internal void Apply(TickerState updated)
    {
        bool reposition = state.FontSize != updated.FontSize || state.AtBottom != updated.AtBottom;
        state = updated;
        FontSize = updated.FontSize;
        InputLanguageBadge.Width = Math.Max(44, updated.FontSize + 16);
        Topmost = updated.AlwaysOnTop;
        InputLanguageBadge.Visibility = updated.ShowInputLanguage ? Visibility.Visible : Visibility.Collapsed;
        if (IsVisible)
        {
            UpdateInputTimer();
            if (reposition) Place();
            RefreshContent();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        source.AddHook(WindowMessage);
        Place();
    }

    protected override void OnClosed(EventArgs e)
    {
        refreshTimer.Stop();
        inputTimer.Stop();
        StopScroll();
        base.OnClosed(e);
    }

    private void UpdateInputTimer()
    {
        if (state.ShowInputLanguage == inputTimer.IsEnabled)
            return;

        if (state.ShowInputLanguage)
        {
            RefreshInputMode();
            inputTimer.Start();
        }
        else
        {
            inputTimer.Stop();
        }
    }

    private void RefreshInputMode()
    {
        string mode = KeyboardInputMode.Read();
        if (InputModeBadge.Text != mode)
            InputModeBadge.Text = mode;
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int displayChange = 0x007E;
        const int settingChange = 0x001A;
        const int setWorkArea = 0x002F;
        const int timeChange = 0x001E;
        if (message == displayChange || (message == settingChange && wParam.ToInt64() == setWorkArea))
            Dispatcher.BeginInvoke(() => { if (IsVisible) Place(); });
        if (message == timeChange)
            Dispatcher.BeginInvoke(RefreshContent);

        return IntPtr.Zero;
    }

    private void Place()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        var screen = Forms.Screen.AllScreens.FirstOrDefault(candidate => candidate.DeviceName == deviceName)
            ?? Forms.Screen.PrimaryScreen;
        if (screen is null)
            return;

        var area = screen.WorkingArea;
        int dpi = (int)GetDpiForWindow(handle);
        Position(dpi);
        int currentDpi = (int)GetDpiForWindow(handle);
        if (currentDpi != dpi)
            Position(currentDpi);

        void Position(int targetDpi)
        {
            int fontSize = state.FontSize;
            int barHeight = Math.Max(MinBarHeight + Math.Max(0, fontSize - TickerState.DefaultFontSize),
                (int)Math.Ceiling(fontSize * 1.5));
            int height = (int)Math.Round(barHeight * (targetDpi == 0 ? 1.0 : targetDpi / 96.0));
            int top = state.AtBottom ? area.Bottom - height : area.Top;
            SetWindowPos(handle, IntPtr.Zero, area.Left, top, area.Width, height, NoActivateOrReorder);
        }
    }

    private void RefreshContent()
    {
        refreshTimer.Stop();
        if (!IsVisible)
            return;

        var now = DateTimeOffset.Now;
        var (content, dateLabel, nextRefresh, urgency) = state.GetContent(now);
        DateLabel.Text = dateLabel ?? "";
        DateBadge.Visibility = dateLabel is null ? Visibility.Collapsed : Visibility.Visible;
        labels = content;
        urgencies = urgency;
        RenderTape();

        if (nextRefresh is { } due)
        {
            refreshTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp((due - now).TotalMilliseconds, 1, 86_400_000));
            refreshTimer.Start();
        }
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible)
            RenderTape();
    }

    private void RenderTape()
    {
        EmptyMessage.Visibility = labels.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (labels.Length == 0)
        {
            StopScroll();
            Tape.Children.Clear();
            return;
        }
        if (Viewport.ActualWidth <= 0) return;

        double offset = -Motion.X;
        // Keep the label at the left edge in place when earlier items change width.
        TapeLabel? anchor = null;
        double anchorX = 0;
        if (scroll != null && Tape.Children[0] is TextBlock { IsArrangeValid: true } previous)
        {
            foreach (Inline inline in previous.Inlines)
            {
                if (inline.Tag is not TapeLabel label) continue;
                double x = inline.ContentStart.GetCharacterRect(LogicalDirection.Forward).Left;
                if (x > offset % period) break;
                anchor = label;
                anchorX = x;
            }
        }

        var style = (Style)FindResource("TapeText");
        var accent = (Brush)FindResource("AlternateItem");
        var separator = (Brush)FindResource("ItemSeparator");
        var imminent = (Brush)FindResource("ImminentItem");
        var overdue = (Brush)FindResource("OverdueItem");
        TextBlock Copy(int copy, bool useAccent)
        {
            if (copy == Tape.Children.Count)
                Tape.Children.Add(new TextBlock { Style = style });
            var block = (TextBlock)Tape.Children[copy];
            if (block.Inlines.Count != labels.Length * 2 - 1 || block.FontSize != state.FontSize)
                block.Inlines.Clear();
            block.FontSize = state.FontSize;
            var existing = block.Inlines.FirstInline;
            for (int index = 0; index < labels.Length; index++)
            {
                if (index > 0 && existing == null)
                    block.Inlines.Add(new Run("     │     ") { Foreground = separator });

                // Match only the original AI label, even when a memo has identical text.
                var usage = state.AiLines.FirstOrDefault(line => ReferenceEquals(line.Text, labels[index]));
                var urgency = urgencies[index];
                Brush color = urgency switch
                {
                    TickerUrgency.Overdue => overdue,
                    TickerUrgency.Imminent => imminent,
                    _ => useAccent ? accent : block.Foreground
                };
                if (urgency == TickerUrgency.None) useAccent = !useAccent;
                var next = existing?.NextInline?.NextInline;
                var label = new TapeLabel(labels[index], usage);
                if (existing?.Tag as TapeLabel != label || existing.Foreground != color)
                {
                    Inline run = usage is null ? new Run(labels[index]) : UsageDisplay.Render(usage, state.FontSize);
                    run.Tag = label;
                    run.Foreground = color;
                    if (urgency != TickerUrgency.None) run.FontWeight = FontWeights.Bold;
                    if (existing == null) block.Inlines.Add(run);
                    else
                    {
                        block.Inlines.InsertBefore(existing, run);
                        block.Inlines.Remove(existing);
                    }
                }
                existing = next;
            }

            return block;
        }

        var first = Copy(0, false);
        first.Margin = default;
        first.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var gap = Math.Max(84, Viewport.ActualWidth / 2 - first.DesiredSize.Width);
        var margin = new Thickness(0, 0, gap, 0);
        double oldPeriod = period;
        period = first.DesiredSize.Width + gap;
        if (scroll != null)
            offset += Math.Floor(offset / oldPeriod) * (period - oldPeriod);
        if (anchor != null && oldPeriod != period)
        {
            first.Arrange(new Rect(first.DesiredSize));
            var match = first.Inlines.Cast<Inline>()
                .Where(i => i.Tag as TapeLabel == anchor)
                .Select(i => i.ContentStart.GetCharacterRect(LogicalDirection.Forward).Left - anchorX)
                .DefaultIfEmpty(0).MinBy(delta => Math.Abs(delta));
            offset += match;
        }
        Canvas.SetTop(Tape, Math.Max(0, (Viewport.ActualHeight - first.DesiredSize.Height) / 2));
        first.Margin = margin;
        // An odd number of items needs two passes to preserve the alternating colors at the loop boundary.
        int passes = urgencies.Count(value => value == TickerUrgency.None) % 2 == 0 ? 1 : 2;
        int copies = (int)Math.Ceiling(Viewport.ActualWidth / period) + passes;
        for (int index = 1; index < copies; index++)
            Copy(index, index % passes != 0).Margin = margin;
        if (Tape.Children.Count > copies)
            Tape.Children.RemoveRange(copies, Tape.Children.Count - copies);

        if (scroll != null && cycleWidth == period * passes && movingRight == state.MoveLeftToRight)
            return;
        bool resume = scroll != null;
        StopScroll();
        movingRight = state.MoveLeftToRight;
        cycleWidth = period * passes;
        double from = state.MoveLeftToRight ? -cycleWidth : 0;
        double to = state.MoveLeftToRight ? 0 : -cycleWidth;
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(cycleWidth / ScrollSpeed))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        scroll = (AnimationClock)animation.CreateClock(true);
        Motion.ApplyAnimationClock(TranslateTransform.XProperty, scroll);
        if (resume)
        {
            double distance = ((movingRight ? -offset : offset) % cycleWidth + cycleWidth) % cycleWidth;
            scroll.Controller!.SeekAlignedToLastTick(TimeSpan.FromSeconds(distance / ScrollSpeed), TimeSeekOrigin.BeginTime);
        }
        if (IsMouseOver)
            scroll.Controller?.Pause();
    }

    private void StopScroll()
    {
        scroll?.Controller?.Remove();
        Motion.ApplyAnimationClock(TranslateTransform.XProperty, null);
        scroll = null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, int flags);
}
