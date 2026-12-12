using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using Forms = System.Windows.Forms;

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
    private StartupRegistration? startupRegistration;
    private DeletedTickerItem? editingDeleted;
    private int[] listOrder = [];
    private DataGridColumn? sortColumn;
    private bool sortDescending;

    internal EditorWindow(TickerState state, Action<TickerState> save,
        Func<System.Threading.Tasks.Task<string>> refreshFeed)
    {
        this.state = state;
        this.save = save;
        this.refreshFeed = refreshFeed;
        InitializeComponent();
        FeedSourceText.Text = state.FeedSource ?? "";
        ContentPicker.SelectedIndex = (int)state.Content;
        ContentPicker.SelectionChanged += Content_SelectionChanged;

        DueText.TextChanged += (_, _) =>
        {
            var schedule = ReadSchedule();
            DatePreview.Text = TickerItem.FormatSchedule(schedule?.Time, schedule?.Day);
        };
        ShowItems(-1);
        var monitors = new List<MonitorOption> { new("기본 모니터 따라가기", null) };
        foreach (var screen in Forms.Screen.AllScreens)
        {
            string name = screen.DeviceName[4..];
            monitors.Add(new(screen.Primary ? $"{name} (주 모니터)" : name, screen.DeviceName));
        }

        MonitorPicker.ItemsSource = monitors;
        MonitorPicker.SelectedValue = state.Monitor;
        if (MonitorPicker.SelectedIndex < 0)
            MonitorPicker.SelectedIndex = 0;
        EdgePicker.SelectedIndex = state.AtBottom ? 1 : 0;
        DirectionPicker.SelectedIndex = state.MoveLeftToRight ? 1 : 0;
        UpdateFontSizeControls();
        DateCheck.IsChecked = state.ShowCurrentDate;
        InputLanguageCheck.IsChecked = state.ShowInputLanguage;
        TopmostCheck.IsChecked = state.AlwaysOnTop;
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
    }

    private void Monitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorPicker.SelectedItem is not MonitorOption selected || selected.DeviceName == state.Monitor)
            return;

        if (Persist(state with { Monitor = selected.DeviceName }, $"티커 표시 모니터를 저장했습니다. ({selected.Label})"))
            return;

        MonitorPicker.SelectionChanged -= Monitor_SelectionChanged;
        MonitorPicker.SelectedItem = e.RemovedItems.Count == 0 ? null : e.RemovedItems[0];
        MonitorPicker.SelectionChanged += Monitor_SelectionChanged;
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
        SaveItemButton.Content = editingDeleted is not null ? "복원" : item is null ? "항목 추가" : "항목 저장";
        EditorTitle.Text = editingDeleted is not null ? "수정 후 복원" : item is null ? "새 항목" : "항목 편집";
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
            Report("내용을 입력하세요.");
            ItemText.Focus();
            return;
        }

        if (ReadSchedule() is not { } schedule)
        {
            Report("12-1 또는 2026-12-01처럼 입력하세요. 필요하면 뒤에 HH:mm을 붙입니다.");
            DueText.Focus();
            return;
        }

        var (due, day) = schedule;
        bool hasDate = due is not null || day is not null;
        var repeat = (RepeatInterval)RepeatPicker.SelectedIndex;
        if (repeat != RepeatInterval.None && !hasDate)
        {
            Report("반복할 일정의 일자를 입력하세요.");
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
            Report("다음 반복 시각이 지원하는 날짜 범위를 벗어납니다.");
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

        string confirmation = advancing ? "완료 처리하고 다음 회차를 저장했습니다." : "항목을 저장했습니다.";
        if (Persist(state with { Items = items.ToArray() }, confirmation))
            ShowItems(index);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        int row = ItemsGrid.SelectedIndex;
        if (row < 0 || MessageBox.Show(this, "선택한 항목을 ‘삭제한 항목’으로 옮기시겠습니까?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        if (Persist(state.DeleteItem(SelectedItemIndex, DateTimeOffset.UtcNow), "‘삭제한 항목’으로 옮겼습니다."))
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
            Report("보관 기간이 지나거나 목록에서 정리된 항목입니다.");
            return;
        }

        if (Persist(updated, "항목을 복원했습니다."))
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
            Persist(state with { FontSize = size }, $"글꼴 크기를 {size}로 저장했습니다."))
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

        if (!Persist(state with { ShowInputLanguage = showInputLanguage }, "표시 설정을 저장했습니다."))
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
            Report("자동 실행 상태를 확인할 수 없습니다.");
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
            Report(enabled ? "로그인 시 자동 실행을 켰습니다." : "로그인 시 자동 실행을 껐습니다.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            StartupCheck.IsChecked = !enabled;
            ReadStartupSetting();
            MessageBox.Show(this, $"자동 실행 설정을 바꿀 수 없습니다.\n\n{error.Message}", Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Content_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var content = (TickerContent)ContentPicker.SelectedIndex;
        if (content == state.Content)
            return;

        string notice = content == TickerContent.FeedOnly && state.FeedSource is null
            ? "표시할 내용을 저장했습니다. 공유 문구 주소를 적용해야 티커에 문구가 나타납니다."
            : "표시할 내용을 저장했습니다.";
        if (!Persist(state with { Content = content }, notice))
            Sync(state);
    }

    // Keeps this window's copy current when the tray menu changes a setting.
    internal void Sync(TickerState updated)
    {
        state = updated;
        ContentPicker.SelectionChanged -= Content_SelectionChanged;
        ContentPicker.SelectedIndex = (int)updated.Content;
        ContentPicker.SelectionChanged += Content_SelectionChanged;
    }

    private async void ApplyFeed_Click(object sender, RoutedEventArgs e)
    {
        string? source = FeedSourceText.Text.Trim() is { Length: > 0 } text ? text : null;
        if (source is not null && TickerFeed.Address(source) is null)
        {
            Report("주소는 https:// 링크나 C:\\… 같은 파일 경로로 입력하세요.");
            FeedSourceText.Focus();
            return;
        }

        if (source != state.FeedSource && !Persist(state with { FeedSource = source }, "공유 문구 주소를 저장했습니다."))
            return;

        ApplyFeedButton.IsEnabled = false;
        Report("공유 문구를 불러오는 중입니다.");
        try
        {
            Report(await refreshFeed());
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
            FileName = "공유문구.txt",
            DefaultExt = ".txt",
            Filter = "텍스트 파일 (*.txt)|*.txt"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, TickerFeed.Sample, new System.Text.UTF8Encoding(true));
            Report($"샘플 파일을 저장했습니다. ({dialog.FileName})");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"샘플 파일을 저장할 수 없습니다.\n\n{error.Message}", Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        Persist(state with
        {
            AlwaysOnTop = TopmostCheck.IsChecked == true,
            AtBottom = EdgePicker.SelectedIndex == 1,
            MoveLeftToRight = DirectionPicker.SelectedIndex == 1,
            ShowCurrentDate = DateCheck.IsChecked == true
        }, "표시 설정을 저장했습니다.");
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
            MessageBox.Show(this, $"저장할 수 없습니다.\n\n{error.Message}", Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void Report(string message)
    {
        Feedback.Text = message;
        UIElementAutomationPeer.FromElement(Feedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private sealed record MonitorOption(string Label, string? DeviceName);
}
