using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ChojemaTickerBar;

[SupportedOSPlatform("windows")]
internal sealed class StartupRegistration(string startupFolder, string executablePath)
{
    private readonly string shortcutPath = Path.Combine(startupFolder, "Chojema TickerBar.lnk");

    public static StartupRegistration ForCurrentUser()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(folder))
            throw new IOException("현재 사용자의 시작프로그램 폴더를 찾을 수 없습니다.");

        string? executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable) ||
            string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Chojema TickerBar 실행 파일의 경로를 찾을 수 없습니다.");

        return new StartupRegistration(folder, executable);
    }

    public bool IsEnabled()
    {
        try
        {
            File.GetAttributes(shortcutPath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }

        string target = ReadOrWriteShortcut();
        if (!string.Equals(target, executablePath, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetFileName(target), "ChojemaTickerBar.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("시작프로그램 폴더에 이름이 같은 다른 바로가기가 있습니다.");

        return true;
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled == IsEnabled())
            return;

        if (enabled)
        {
            Directory.CreateDirectory(startupFolder);
            ReadOrWriteShortcut(executablePath);
            if (!IsEnabled())
                throw new IOException("시작프로그램 바로가기를 저장하지 못했습니다.");
        }
        else
        {
            File.Delete(shortcutPath);
        }
    }

    private string ReadOrWriteShortcut(string? target = null)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
            throw new IOException("Windows 바로가기 기능을 사용할 수 없습니다.");

        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            try
            {
                if (target is not null)
                {
                    shortcut.TargetPath = target;
                    shortcut.WorkingDirectory = Path.GetDirectoryName(target);
                    shortcut.Save();
                }

                return shortcut.TargetPath;
            }
            finally
            {
                Marshal.ReleaseComObject((object)shortcut);
            }
        }
        finally
        {
            Marshal.ReleaseComObject((object)shell);
        }
    }
}
