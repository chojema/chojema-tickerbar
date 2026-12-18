using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Forms = System.Windows.Forms;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

public partial class EditorWindow : Window
{
    private const string DayFormat = "yyyy-MM-dd";
    private const string DateTimeFormat = "yyyy-MM-dd HH:mm";
    private static readonly string[] DayInputs = [DayFormat, "yyyy-M-d", "M-d", "M/d"];
    private static readonly string[] TimeInputs = [DateTimeFormat, "yyyy-M-d HH:mm", "M-d HH:mm", "M/d HH:mm"];
    private readonly Action<TickerState> save;
    private readonly Func<System.Threading.Tasks.Task<string>> refreshFeed;
    private TickerState state;
    private readonly TickerState opening;
    private readonly bool? openingStartup;
    private bool syncing;
    private static readonly Version CurrentVersion = typeof(EditorWindow).Assembly.GetName().Version!;
    private const string LatestRelease = "https://github.com/chojema/chojema-tickerbar/releases/latest";
    private StartupRegistration? startupRegistration;
    private DeletedTickerItem? editingDeleted;
    private int[] listOrder = [];
    private DataGridColumn? sortColumn;
    private bool sortDescending;

    internal EditorWindow(TickerState state, Action<TickerState> save,
        Func<System.Threading.Tasks.Task<string>> refreshFeed)
    {
        opening = this.state = state;
        this.save = save;
        this.refreshFeed = refreshFeed;
        InitializeComponent();
        VersionLabel.Text = $"Chojema TickerBar v{CurrentVersion.ToString(3)}";
        foreach (var check in new[] { AiCodex, AiClaude, AiGemini, AiClaudeGpt })
        {
            string label = (string)check.Content;
            string service = check == AiCodex || check == AiClaude ? label : "Antigravity";
            System.Windows.Automation.AutomationProperties.SetName(check, label);
            check.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { UsageDisplay.Icon(service, 18), new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } }
            };
        }
        ReadAiOptions();
        ServicePicker.SelectionChanged += (_, e) =>
        {
            if (ServicePicker.SelectedIndex >= 0 && ServicePicker.SelectedIndex != (int)this.state.Ai.Display)
                Ai_Click(ServicePicker, e);
        };
        Language = XmlLanguage.GetLanguage(English ? "en-US" : "ko-KR");
        LanguagePicker.SelectionChanged += Language_SelectionChanged;
        ContentPicker.SelectionChanged += Content_SelectionChanged;

        DueText.TextChanged += (_, _) =>
        {
            var schedule = ReadSchedule();
            DatePreview.Text = TickerItem.FormatSchedule(schedule?.Time, schedule?.Day);
        };
        ShowItems(-1);
        var monitors = new List<MonitorOption> { new(T("기본 모니터 따라가기", "Follow the main display"), null) };
        var screens = Forms.Screen.AllScreens;
        foreach (var screen in screens)
        {
            string name = screen.DeviceName[4..];
            string label = screen.Primary ? T($"{name} (주 모니터)", $"{name} (main display)") : name;
            monitors.Add(new(label, screen.DeviceName));
            if (screens.Length < 2) continue;
            var box = new CheckBox { Content = label, Tag = screen.DeviceName, Margin = new Thickness(0, 8, 24, 0) };
            box.Checked += MonitorCheck_Changed;
            box.Unchecked += MonitorCheck_Changed;
            MonitorChecks.Children.Add(box);
        }
        if (screens.Length > 1)
        {
            monitors.Add(new(T("모든 모니터", "All displays"), TickerState.AllMonitors));
            monitors.Add(new(T("여러 모니터 선택", "Choose displays"), ChooseMonitors));
        }

        MonitorPicker.ItemsSource = monitors;
        ReadDisplayOptions();
        MonitorPicker.SelectionChanged += Monitor_SelectionChanged;
        EdgePicker.SelectionChanged += Setting_Changed;
        DirectionPicker.SelectionChanged += Setting_Changed;
        InputLanguageCheck.Checked += InputLanguage_Changed;
        InputLanguageCheck.Unchecked += InputLanguage_Changed;
        foreach (var toggle in new[] { DateCheck, TopmostCheck })
        {
            toggle.Checked += Setting_Changed;
            toggle.Unchecked += Setting_Changed;
        }
        ReadStartupSetting();
        openingStartup = startupRegistration is null ? null : StartupCheck.IsChecked;
    }

    private void ReadDisplayOptions()
    {
        syncing = true;
        Sync(state);
        FeedSourceText.Text = state.FeedSource ?? "";
        MonitorPicker.SelectedValue = state.Monitor?.Contains(TickerState.MonitorSeparator) == true
            ? ChooseMonitors : state.Monitor;
        if (MonitorPicker.SelectedIndex < 0)
            MonitorPicker.SelectedIndex = 0;
        ShowMonitorChecks();
        EdgePicker.SelectedIndex = state.AtBottom ? 1 : 0;
        DirectionPicker.SelectedIndex = state.MoveLeftToRight ? 1 : 0;
        UpdateFontSizeControls();
        DateCheck.IsChecked = state.ShowCurrentDate;
        InputLanguageCheck.IsChecked = state.ShowInputLanguage;
        TopmostCheck.IsChecked = state.AlwaysOnTop;
        syncing = false;
    }

    private void Monitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || MonitorPicker.SelectedItem is not MonitorOption selected)
            return;

        // Choosing starts from the displays showing the ticker now; saving waits for a box to change.
        if (selected.DeviceName != ChooseMonitors && selected.DeviceName != state.Monitor &&
            !Persist(state with { Monitor = selected.DeviceName }, T($"티커 표시 모니터를 저장했습니다. ({selected.Label})", $"Display saved. ({selected.Label})")))
        {
            MonitorPicker.SelectionChanged -= Monitor_SelectionChanged;
            MonitorPicker.SelectedItem = e.RemovedItems.Count == 0 ? null : e.RemovedItems[0];
            MonitorPicker.SelectionChanged += Monitor_SelectionChanged;
        }
        syncing = true;
        ShowMonitorChecks();
        syncing = false;
    }

    private void ShowMonitorChecks()
    {
        MonitorChecks.Visibility = Equals(MonitorPicker.SelectedValue, ChooseMonitors) ? Visibility.Visible : Visibility.Collapsed;
        var boxes = MonitorChecks.Children.OfType<CheckBox>().ToArray();
        var shown = TickerState.TargetMonitors(state.Monitor, boxes.Select(box => (string)box.Tag).ToArray(),
            Forms.Screen.PrimaryScreen?.DeviceName ?? "");
        foreach (var box in boxes)
            box.IsChecked = shown.Contains((string)box.Tag);
    }

    private void MonitorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (syncing)
            return;

        var box = (CheckBox)sender;
        var chosen = MonitorChecks.Children.OfType<CheckBox>().Where(item => item.IsChecked == true)
            .Select(item => (string)item.Tag).ToArray();
        if (chosen.Length > 0 && Persist(state with { Monitor = string.Join(TickerState.MonitorSeparator, chosen) },
                T($"티커 표시 모니터를 저장했습니다. ({chosen.Length}개)", $"Displays saved. ({chosen.Length})")))
            return;

        if (chosen.Length == 0)
            Report(T("모니터를 하나 이상 고르세요.", "Choose at least one display."));
        syncing = true;
        box.IsChecked = !box.IsChecked;
        syncing = false;
    }

    private void Items_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        editingDeleted = null;
        SetFields();
    }

    private void Items_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        int selected = SelectedItemIndex;
        (sortColumn, sortDescending) = sortColumn != e.Column ? (e.Column, false)
            : sortDescending ? (null, false) : (e.Column, true);

        // Sorting keeps the same item selected, so unsaved input must not be reloaded.
        ItemsGrid.SelectionChanged -= Items_SelectionChanged;
        ShowItems(selected);
        ItemsGrid.SelectionChanged += Items_SelectionChanged;
    }

    // Rows are sorted for display only; this is the position in state.Items.
    private int SelectedItemIndex => ItemsGrid.SelectedIndex < 0 ? -1 : listOrder[ItemsGrid.SelectedIndex];

    private void ShowItems(int selected)
    {
        var sort = sortColumn is null ? ItemSort.None : Enum.Parse<ItemSort>(sortColumn.SortMemberPath);
        listOrder = state.ListOrder(sort, sortDescending, DateTimeOffset.Now);
        ItemsGrid.ItemsSource = listOrder.Select(index => state.Items[index]).ToArray();
        foreach (var column in ItemsGrid.Columns)
            column.SortDirection = column != sortColumn ? null
                : sortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        ItemsGrid.SelectedIndex = Array.IndexOf(listOrder, selected);
        if (ItemsGrid.SelectedItem is { } item)
            ItemsGrid.ScrollIntoView(item);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        editingDeleted = null;
        ItemsGrid.SelectedIndex = -1;
        SetFields();
        Report("");
        ItemText.Focus();
    }

    private void SetFields()
    {
        var item = editingDeleted?.Item ?? ItemsGrid.SelectedItem as TickerItem;
        ItemText.Text = item?.Text ?? "";
        DueText.Text = item?.DueDate?.ToString(DayFormat, CultureInfo.InvariantCulture) ??
            item?.DueAt?.ToLocalTime().ToString(DateTimeFormat, CultureInfo.InvariantCulture) ?? "";
        PinnedCheck.IsChecked = item?.Pinned ?? false;
        RepeatPicker.SelectedIndex = (int)(item?.Repeat ?? RepeatInterval.None);
        CompletedCheck.IsChecked = item?.Completed ?? false;
        SaveItemButton.Content = editingDeleted is not null ? T("복원", "Restore") : item is null ? T("항목 추가", "Add item") : T("항목 저장", "Save item");
        EditorTitle.Text = editingDeleted is not null ? T("수정 후 복원", "Edit and restore") : item is null ? T("새 항목", "New item") : T("항목 편집", "Edit item");
        DeleteButton.IsEnabled = ItemsGrid.SelectedIndex >= 0;
        DeleteButton.Visibility = editingDeleted is null ? Visibility.Visible : Visibility.Collapsed;
        CancelRestoreButton.Visibility = editingDeleted is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private (DateTimeOffset? Time, DateOnly? Day)? ReadSchedule()
    {
        string input = DueText.Text.Trim();
        if (input.Length == 0)
            return (null, null);
        if (DateOnly.TryParseExact(input, DayInputs, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return (null, day);
        if (DateTimeOffset.TryParseExact(input, TimeInputs, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var time))
            return (time, null);
        return null;
    }

    private DateTime PickerTime
    {
        get
        {
            var schedule = ReadSchedule();
            return schedule?.Time?.LocalDateTime ?? schedule?.Day?.ToDateTime(TimeOnly.MinValue) ?? DateTime.Now;
        }
    }

    private void OpenCalendar_Click(object sender, RoutedEventArgs e)
    {
        var date = PickerTime.Date;
        DueCalendar.SelectedDate = date;
        DueCalendar.DisplayDate = date;
        CalendarPopup.IsOpen = true;
        DueCalendar.Focus();
    }

    private void ApplyDate_Click(object sender, RoutedEventArgs e)
    {
        if (DueCalendar.SelectedDate is { } date)
            DueText.Text = ReadSchedule()?.Time is { } time
                ? (date + time.LocalDateTime.TimeOfDay).ToString(DateTimeFormat, CultureInfo.InvariantCulture)
                : date.ToString(DayFormat, CultureInfo.InvariantCulture);

        CalendarPopup.IsOpen = false;
        DueText.Focus();
    }

    private void OpenClock_Click(object sender, RoutedEventArgs e)
    {
        HourList.ItemsSource ??= Enumerable.Range(0, 24).Select(value => value.ToString("00")).ToArray();
        MinuteList.ItemsSource ??= Enumerable.Range(0, 60).Select(value => value.ToString("00")).ToArray();
        var time = PickerTime;
        HourList.SelectedIndex = time.Hour;
        MinuteList.SelectedIndex = time.Minute;
        ClockPopup.IsOpen = true;
        HourList.ScrollIntoView(HourList.SelectedItem);
        MinuteList.ScrollIntoView(MinuteList.SelectedItem);
        HourList.Focus();
    }

    private void ApplyTime_Click(object sender, RoutedEventArgs e)
    {
        if (HourList.SelectedIndex >= 0 && MinuteList.SelectedIndex >= 0)
        {
            var time = PickerTime.Date.AddHours(HourList.SelectedIndex).AddMinutes(MinuteList.SelectedIndex);
            DueText.Text = time.ToString(DateTimeFormat, CultureInfo.InvariantCulture);
        }

        ClockPopup.IsOpen = false;
        DueText.Focus();
    }

    private void ClearTime_Click(object sender, RoutedEventArgs e)
    {
        if (ReadSchedule()?.Time is { } time)
            DueText.Text = time.LocalDateTime.ToString(DayFormat, CultureInfo.InvariantCulture);

        ClockPopup.IsOpen = false;
        DueText.Focus();
    }

    private void Picker_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        CalendarPopup.IsOpen = false;
        ClockPopup.IsOpen = false;
        DueText.Focus();
        e.Handled = true;
    }

    private void Completed_Checked(object sender, RoutedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is TickerItem { Repeat: not RepeatInterval.None, Completed: false } item &&
            RepeatPicker.SelectedIndex == (int)item.Repeat && ItemText.Text.Trim() == item.Text &&
            ReadSchedule() is { } schedule && schedule.Time == item.DueAt && schedule.Day == item.DueDate)
        {
            SaveItem_Click(sender, e);
        }
    }

    private void SaveItem_Click(object sender, RoutedEventArgs e)
    {
        string text = ItemText.Text.Trim();
        if (text.Length == 0)
        {
            Report(T("내용을 입력하세요.", "Enter some text."));
            ItemText.Focus();
            return;
        }

        if (ReadSchedule() is not { } schedule)
        {
            Report(T("12-1 또는 2026-12-01처럼 입력하세요. 필요하면 뒤에 HH:mm을 붙입니다.", "Enter a date like 12-1 or 2026-12-01, followed by HH:mm if needed."));
            DueText.Focus();
            return;
        }

        var (due, day) = schedule;
        bool hasDate = due is not null || day is not null;
        var repeat = (RepeatInterval)RepeatPicker.SelectedIndex;
        if (repeat != RepeatInterval.None && !hasDate)
        {
            Report(T("반복할 일정의 일자를 입력하세요.", "Enter a date for the repeating item."));
            DueText.Focus();
            return;
        }

        var previous = editingDeleted?.Item ?? ItemsGrid.SelectedItem as TickerItem;
        var item = new TickerItem(text, due, !hasDate && PinnedCheck.IsChecked == true,
            CompletedCheck.IsChecked == true, repeat, DueDate: day);
        if (previous is not null && previous.Repeat == repeat && previous.CalendarDate == item.CalendarDate)
            item = item with { RepeatDay = previous.RepeatDay };
        bool advancing = item.Completed && repeat != RepeatInterval.None;
        try
        {
            item = item.AdvanceIfCompleted();
        }
        catch (ArgumentOutOfRangeException)
        {
            Report(T("다음 반복 시각이 지원하는 날짜 범위를 벗어납니다.", "The next occurrence is outside the supported date range."));
            return;
        }
        if (editingDeleted is { } entry)
        {
            Restore(entry, item);
            return;
        }

        var items = new List<TickerItem>(state.Items);
        int index = SelectedItemIndex;
        if (index >= 0)
            items[index] = item;
        else
        {
            index = items.Count;
            items.Add(item);
        }

        string confirmation = advancing ? T("완료 처리하고 다음 회차를 저장했습니다.", "Marked as done and moved to the next occurrence.") : T("항목을 저장했습니다.", "Item saved.");
        if (Persist(state with { Items = items.ToArray() }, confirmation))
            ShowItems(index);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        int row = ItemsGrid.SelectedIndex;
        if (row < 0 || MessageBox.Show(this, T("선택한 항목을 ‘삭제한 항목’으로 옮기시겠습니까?", "Move the selected item to Deleted items?"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        if (Persist(state.DeleteItem(SelectedItemIndex, DateTimeOffset.UtcNow), T("‘삭제한 항목’으로 옮겼습니다.", "Moved to Deleted items.")))
        {
            ShowItems(-1);
            ItemsGrid.SelectedIndex = Math.Min(row, state.Items.Length - 1);
        }
    }

    private void DeletedGrid_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
            RefreshDeletedItems();
    }

    private void RefreshDeletedItems() =>
        DeletedGrid.ItemsSource = state.PruneDeletedItems(DateTimeOffset.UtcNow).DeletedItems;

    private void DeletedGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        EditRestoreButton.IsEnabled = RestoreButton.IsEnabled = DeletedGrid.SelectedItem is DeletedTickerItem;

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (DeletedGrid.SelectedItem is DeletedTickerItem entry)
            Restore(entry, entry.Item);
    }

    private void EditRestore_Click(object sender, RoutedEventArgs e)
    {
        if (DeletedGrid.SelectedItem is not DeletedTickerItem entry)
            return;

        ItemsGrid.SelectedIndex = -1;
        editingDeleted = entry;
        EditorTabs.SelectedItem = ItemsTab;
        SetFields();
        Report("");
        ItemText.Focus();
    }

    private void CancelRestore_Click(object sender, RoutedEventArgs e) => ShowDeletedItems();

    private void ShowDeletedItems()
    {
        editingDeleted = null;
        SetFields();
        EditorTabs.SelectedItem = DeletedTab;
        RefreshDeletedItems();
        Report("");
        DeletedGrid.Focus();
    }

    private void Restore(DeletedTickerItem entry, TickerItem item)
    {
        var updated = state.RestoreItem(entry, item, DateTimeOffset.UtcNow);
        if (updated is null)
        {
            ShowDeletedItems();
            Report(T("보관 기간이 지나거나 목록에서 정리된 항목입니다.", "This item has expired or was removed from the list."));
            return;
        }

        if (Persist(updated, T("항목을 복원했습니다.", "Item restored.")))
        {
            editingDeleted = null;
            EditorTabs.SelectedItem = ItemsTab;
            ShowItems(state.Items.Length - 1);
            ItemsGrid.Focus();
        }
    }

    private void FontSize_Click(object sender, RoutedEventArgs e)
    {
        int size = state.FontSize + (sender == IncreaseFontSize ? 1 : -1);
        if (size is >= TickerState.MinFontSize and <= TickerState.MaxFontSize &&
            Persist(state with { FontSize = size }, T($"글꼴 크기를 {size}로 저장했습니다.", $"Font size saved as {size}.")))
            UpdateFontSizeControls();
    }

    private void UpdateFontSizeControls()
    {
        FontSizeValue.Text = state.FontSize.ToString(CultureInfo.CurrentCulture);
        DecreaseFontSize.IsEnabled = state.FontSize > TickerState.MinFontSize;
        IncreaseFontSize.IsEnabled = state.FontSize < TickerState.MaxFontSize;
    }

    private void InputLanguage_Changed(object sender, RoutedEventArgs e)
    {
        bool showInputLanguage = InputLanguageCheck.IsChecked == true;
        if (showInputLanguage == state.ShowInputLanguage)
            return;

        if (!Persist(state with { ShowInputLanguage = showInputLanguage }, T("표시 설정을 저장했습니다.", "Display settings saved.")))
            InputLanguageCheck.IsChecked = state.ShowInputLanguage;
    }

    private void ReadStartupSetting()
    {
        try
        {
            var registration = StartupRegistration.ForCurrentUser();
            StartupCheck.IsChecked = registration.IsEnabled();
            startupRegistration = registration;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            startupRegistration = null;
            StartupCheck.IsEnabled = false;
            StartupCheck.ToolTip = error.Message;
            ToolTipService.SetShowOnDisabled(StartupCheck, true);
            Report(T("자동 실행 상태를 확인할 수 없습니다.", "Cannot check the startup setting."));
        }
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        if (startupRegistration is null)
            return;

        bool enabled = StartupCheck.IsChecked == true;
        try
        {
            startupRegistration.SetEnabled(enabled);
            Report(enabled ? T("로그인 시 자동 실행을 켰습니다.", "Start at sign-in is on.") : T("로그인 시 자동 실행을 껐습니다.", "Start at sign-in is off."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            StartupCheck.IsChecked = !enabled;
            ReadStartupSetting();
            MessageBox.Show(this, T($"자동 실행 설정을 바꿀 수 없습니다.\n\n{error.Message}", $"Cannot change the startup setting.\n\n{error.Message}"), Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var language = (UiLanguage)LanguagePicker.SelectedIndex;
        if (language != state.Language && !Persist(state with { Language = language },
            RestartNotice(language)))
            LanguagePicker.SelectedIndex = (int)state.Language;
    }

    private void Content_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var content = (TickerContent)ContentPicker.SelectedIndex;
        if (content == state.Content)
            return;

        string notice = content == TickerContent.FeedOnly && state.FeedSource is null
            ? T("표시할 내용을 저장했습니다. 공유 문구 주소를 적용해야 티커에 문구가 나타납니다.", "Content setting saved. Apply a shared message address to see messages on the ticker.")
            : T("표시할 내용을 저장했습니다.", "Content setting saved.");
        if (!Persist(state with { Content = content }, notice))
            Sync(state);
    }

    // Keeps this window's copy current when the tray menu changes a setting.
    internal void Sync(TickerState updated)
    {
        state = updated;
        LanguagePicker.SelectedIndex = (int)updated.Language;
        ContentPicker.SelectionChanged -= Content_SelectionChanged;
        ContentPicker.SelectedIndex = (int)updated.Content;
        ContentPicker.SelectionChanged += Content_SelectionChanged;
    }

    private async void ApplyFeed_Click(object sender, RoutedEventArgs e)
    {
        string? source = FeedSourceText.Text.Trim() is { Length: > 0 } text ? text : null;
        if (source is not null && TickerFeed.Address(source) is null)
        {
            Report(T("주소는 https:// 링크나 C:\\… 같은 파일 경로로 입력하세요.", "Enter an https:// link or a file path such as C:\\…"));
            FeedSourceText.Focus();
            return;
        }

        if (source != state.FeedSource && !Persist(state with { FeedSource = source }, T("공유 문구 주소를 저장했습니다.", "Shared message address saved.")))
            return;

        ApplyFeedButton.IsEnabled = false;
        Report(T("공유 문구를 불러오는 중입니다.", "Loading shared messages…"));
        try
        {
            var message = await refreshFeed();
            if (source == state.FeedSource) Report(message);
        }
        finally
        {
            ApplyFeedButton.IsEnabled = true;
        }
    }

    private void SaveFeedSample_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = T("공유문구.txt", "shared-messages.txt"),
            DefaultExt = ".txt",
            Filter = T("텍스트 파일 (*.txt)|*.txt", "Text files (*.txt)|*.txt")
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, TickerFeed.Sample, new System.Text.UTF8Encoding(true));
            Report(T($"샘플 파일을 저장했습니다. ({dialog.FileName})", $"Sample file saved. ({dialog.FileName})"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, T($"샘플 파일을 저장할 수 없습니다.\n\n{error.Message}", $"Cannot save the sample file.\n\n{error.Message}"), Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal void ShowUsage(UsageLine[] lines)
    {
        AiStatus.Inlines.Clear();
        foreach (var line in lines)
        {
            if (AiStatus.Inlines.Count > 0)
                AiStatus.Inlines.Add(new System.Windows.Documents.LineBreak());
            AiStatus.Inlines.Add(UsageDisplay.Render(line, AiStatus.FontSize));
        }
    }

    private void ReadAiOptions()
    {
        var ai = state.Ai;
        AiEnabled.IsChecked = ai.Enabled;
        AiCodex.IsChecked = ai.Codex;
        AiClaude.IsChecked = ai.Claude;
        AiGemini.IsChecked = ai.Antigravity && ai.Gemini;
        AiClaudeGpt.IsChecked = ai.Antigravity && ai.ClaudeGpt;
        AiUsed.IsChecked = ai.Used;
        AiReset.IsChecked = ai.Reset;
        AiOnly.IsChecked = ai.Only;
        ServicePicker.SelectedIndex = (int)ai.Display;
    }

    private void Ai_Click(object sender, RoutedEventArgs e)
    {
        var ai = new AiOptions(
            Enabled: AiEnabled.IsChecked == true, Codex: AiCodex.IsChecked == true, Claude: AiClaude.IsChecked == true,
            Antigravity: AiGemini.IsChecked == true || AiClaudeGpt.IsChecked == true,
            Used: AiUsed.IsChecked == true, Reset: AiReset.IsChecked == true, Only: AiOnly.IsChecked == true,
            Gemini: AiGemini.IsChecked == true, ClaudeGpt: AiClaudeGpt.IsChecked == true,
            Display: (ServiceDisplay)ServicePicker.SelectedIndex);
        if (!ai.Codex && !ai.Claude && !ai.Antigravity)
        {
            ReadAiOptions();
            Report(T("서비스를 하나 이상 선택하세요.", "Select at least one service."));
            return;
        }
        if (!Persist(state with { Ai = ai }, T("AI 사용량 설정을 저장했습니다.", "AI usage settings saved.")))
            ReadAiOptions();
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (syncing) return;
        Persist(state with
        {
            AlwaysOnTop = TopmostCheck.IsChecked == true,
            AtBottom = EdgePicker.SelectedIndex == 1,
            MoveLeftToRight = DirectionPicker.SelectedIndex == 1,
            ShowCurrentDate = DateCheck.IsChecked == true
        }, T("표시 설정을 저장했습니다.", "Display settings saved."));
    }

    private bool Persist(TickerState updated, string success)
    {
        try
        {
            updated = updated.PruneDeletedItems(DateTimeOffset.UtcNow);
            save(updated);
            state = updated;
            Report(success);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, T($"저장할 수 없습니다.\n\n{error.Message}", $"Cannot save.\n\n{error.Message}"), Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void RestoreSettings_Click(object sender, RoutedEventArgs e)
    {
        bool undo = sender == UndoSettings;
        bool display = sender == ResetDisplay;
        var target = undo ? state.WithSettingsFrom(opening) :
            display ? state.WithSettingsFrom(new TickerState { Ai = state.Ai }) : state with { Ai = new() };
        bool? startup = undo ? openingStartup : display ? false : null;
        if (display && (StartupCheck.IsChecked == true || state.FeedSource is not null) &&
            MessageBox.Show(this, T("표시 설정을 기본값으로 복원하면 공유 문구 주소가 지워지고 자동 실행이 꺼집니다. 계속하시겠습니까?",
                "Restoring display defaults clears the shared message address and turns off start at sign-in. Continue?"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        bool refresh = state.FeedSource != target.FeedSource;
        string message = undo ? T("창을 열 때의 설정으로 되돌렸습니다.", "Restored settings from when this window opened.")
            : T("이 탭의 기본값을 복원했습니다.", "Restored defaults for this tab.");
        if (target.Language != state.Language)
            message += " " + RestartNotice(target.Language);
        if (!Persist(target, message)) return;
        ReadAiOptions();
        if (undo || display)
        {
            ReadDisplayOptions();
            if (refresh) _ = refreshFeed();
            if (startupRegistration is not null && startup is bool enabled && StartupCheck.IsChecked != enabled)
            {
                StartupCheck.IsChecked = enabled;
                Startup_Click(StartupCheck, e);
                if (StartupCheck.IsChecked == enabled) Report(message);
            }
        }
    }

    private void CloseEditor_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        if (CalendarPopup.IsOpen || ClockPopup.IsOpen)
            Picker_PreviewKeyDown(this, e);
        else
        {
            e.Handled = true;
            Close();
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdate.IsEnabled = false;
        Report(T("새 버전을 확인하고 있습니다.", "Checking for updates…"));
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024 * 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"ChojemaTickerBar/{CurrentVersion.ToString(3)}");
            using var json = JsonDocument.Parse(await client.GetStringAsync(
                "https://api.github.com/repos/chojema/chojema-tickerbar/releases/latest"));
            if (!IsVisible) return;
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
                !Version.TryParse(tag.GetString()!.TrimStart('v'), out var latest))
                throw new JsonException();
            if (latest <= CurrentVersion)
            {
                Report(T("현재 최신 버전을 사용하고 있습니다.", "You are up to date."));
                return;
            }
            string notice = T($"새 버전 v{latest}이 있습니다.", $"Version {latest} is available.");
            Report(notice);
            if (MessageBox.Show(this, notice + " " + T("다운로드 페이지를 여시겠습니까?", "Open the download page?"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LatestRelease) { UseShellExecute = true });
        }
        catch (Exception error) when (error is HttpRequestException or System.Threading.Tasks.TaskCanceledException or JsonException)
        {
            Report(T("업데이트를 확인할 수 없습니다. 잠시 후 다시 시도하세요.", "Could not check for updates. Try again later."));
        }
        catch (Win32Exception)
        {
            Report(T("다운로드 페이지를 열 수 없습니다.", "Could not open the download page.") + " " + LatestRelease);
        }
        finally { CheckUpdate.IsEnabled = true; }
    }

    private void Report(string message)
    {
        Feedback.Text = message;
        UIElementAutomationPeer.FromElement(Feedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private sealed record MonitorOption(string Label, string? DeviceName)
    {
        // Screen readers announce the item by this text.
        public override string ToString() => Label;
    }
    // Picker value that reveals the display check boxes; never saved as such.
    private const string ChooseMonitors = ";";
}
