# Chojema TickerBar

<img src="docs/images/app-icon.png" alt="Chojema TickerBar app icon" width="80">

Chojema TickerBar scrolls appointments, notes, and shared messages along the edge of your Windows screen. Turn on **AI usage** to see how much of your Codex, Claude Code, and Antigravity limits you’ve used or have left and when they reset. You can also show AI usage on its own.

Appointments and notes stay on your PC. The app reads shared messages from a file you specify. When you enable AI usage, it retrieves usage for the selected services through their command-line tools or a local integration file.

[한국어](README.md) | English

The app follows your Windows display language: Korean on Korean Windows, English otherwise.

## Install

1. Install the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Download `ChojemaTickerBar.exe` from [Releases](https://github.com/chojema/chojema-tickerbar/releases/latest), put it in any folder, and run it.

The app is unsigned, so Windows may show a warning on first launch. Choose **More info**, then **Run anyway**.

To start the app at sign-in, turn on **Start at Windows sign-in** at the bottom of Display settings. It is off by default.

## Screenshots

![The ticker showing appointments and notes along the edge of the screen](docs/images/en/ticker.png)

### Appointments and notes

![The appointment and note list with date and repeat controls in the editor](docs/images/en/schedule-editor.png)

### Deleted items

![The deleted items list with Restore and Edit and restore buttons](docs/images/en/deleted-items.png)

## Usage

- **Manage items**: Double-click the ticker or the tray icon.
- **Dates**: Type `12-1`, `2026-12-01`, or `12-1 14:30`, or pick with the calendar and clock buttons. Leave the date empty to make a note.
- **Repeat**: Choose daily, weekly, monthly, or yearly. Checking **Done** on a recurring item moves it to the next occurrence.
- **Sorting the list**: Completed items always stay at the bottom. Click the **Text**, **Schedule**, or **Status** header to switch between ascending, descending, and the order you entered them. The ticker order does not change.
- **Deleted items** are kept for 30 days, up to 100 items. Open **Deleted items** and choose **Restore** or **Edit and restore**.
- **Warnings**: Items due within 24 hours (1 hour for daily items) are shown in a warning color as **[Due soon]**, and missed recurring items as **[Overdue]**.
- **Display settings**: Change the monitor, top or bottom edge, scroll direction, font size (12–60, default 15), date and input language badges, and always-on-top mode. Changes apply immediately. Use the **−** and **+** buttons to change the font size one step at a time. The ticker grows taller at larger font sizes. With two or more displays, choose **All displays**, or choose **Choose displays** and select the ones you want, to show the ticker on several screens at once.
- **Language**: Right-click the tray icon and choose Korean or English under **언어(Language)**. The same setting is at the top of Display settings. The change takes effect after you restart the app.
- **Shared message file**: Paste a Dropbox, Google Docs, or Google Drive share link, or a file path, into **Shared message file** in Display settings and choose **Apply**. The app reads that text file every 15 seconds and shows one message per line. This lets you change the messages from a phone or another PC without showing the editor on a shared screen. Blank lines and lines starting with `#` are skipped. **Save sample file…** saves an example. Share it so that anyone with the link can view it. Anyone with the link can open the file, so keep personal information out of it.
- **Content**: Choose **Content** to show your own items and shared messages together (default), only your items, or only shared messages. You can also switch it from the tray menu without opening the editor, so your item list never appears on a shared screen. Showing only shared messages also hides the due-soon and overdue warnings for your items.
- **Hide and exit**: Use the tray menu to hide the ticker or exit. The **×** at the right end of the bar also exits.

The left end of the bar shows the input mode of the current window (**한** for Korean, **A** for English), and the right end shows today's date. You can hide either label in Display settings.

### Settings and updates

The bottom of the window shows your version. Select **Check for updates** to compare it with the latest GitHub release. **Close** or Esc closes the window and keeps the ticker running.

**Undo settings changes** restores the settings from when you opened the window and keeps your appointments, notes, and deleted items. **Restore defaults** affects only the current tab. Restoring display defaults clears the shared message address and turns off start at sign-in.

### AI usage

Double-click the ticker, open **AI usage**, and turn on **Show AI usage on the ticker**. It is off by default. Select services and show remaining or used percentages for the 5-hour and weekly limits, with optional reset times. The ring beside each percentage always shows the remaining quota.

- For Codex and Antigravity, install and sign in to each CLI. The ticker checks every minute. You can select **Gemini** and **Claude and GPT** separately for Antigravity.
- For Claude Code, enable status line integration in AIUsageWidget and start a session. The ticker reads the local usage file every 15 seconds.

Under **Service labels on ticker**, choose **Icon only** (default), **Icon and name**, or **Name only**. Antigravity model group names remain visible in all three modes.

For 5-hour limits, the ticker shows the reset time and a countdown, such as “14:00 reset/in 1h 15m”. Resets after midnight include “tomorrow”. Weekly limits show the weekday, reset time and countdown, such as “Sun 14:00 reset/in 3d 4h”. With 24 hours or less remaining, the countdown switches to hours and minutes.

**Show only AI usage** hides appointments, notes, and shared messages. AI usage stays visible even in shared messages only mode. Turn off AI usage before sharing your screen if needed.

## Data location

`%LOCALAPPDATA%\Chojema TickerBar\state.json`

To uninstall, delete the executable and this folder.

## License

Service icons from [LobeHub](https://github.com/lobehub/lobe-icons). See the [icon license](Assets/LobeHub-LICENSE.txt).

[MIT](LICENSE)
