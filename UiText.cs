using System.Globalization;

namespace ChojemaTickerBar;

// System stays first so saved files without the setting follow Windows.
internal enum UiLanguage { System, Korean, English }

// Every text is written as a Korean and English pair where it is used.
internal static class UiText
{
    public static bool English { get; private set; } = Resolve(UiLanguage.System);

    // Call before any window or menu is created: existing ones keep their text.
    public static void Use(UiLanguage language) => English = Resolve(language);

    public static string T(string korean, string english) => English ? english : korean;

    // In the chosen language, because its reader may not know the current one.
    public static string RestartNotice(UiLanguage language) => Resolve(language)
        ? "Language saved. Exit and reopen the app to apply it."
        : "언어를 저장했습니다. 앱을 종료하고 다시 실행하면 바뀝니다.";

    private static bool Resolve(UiLanguage language) => language == UiLanguage.System
        ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ko"
        : language == UiLanguage.English;
}
