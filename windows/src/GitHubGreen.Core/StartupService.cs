using Microsoft.Win32;
#pragma warning disable CA1416 // Guarded by IsWindows at runtime; registry APIs are Windows-only.

namespace GitHubGreen.Core;

/// <summary>Controls the per-user Windows Run entry used for launching at sign-in.</summary>
public static class StartupService
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "GitHubGreen";

    private static bool IsWindows
    {
        get
        {
#if NETFRAMEWORK
            return true;
#else
            return OperatingSystem.IsWindows();
#endif
        }
    }

    private static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var trimmed = path!.Trim().Trim('"');
        try { return Path.GetFullPath(trimmed); } catch { return trimmed; }
    }

    public static bool IsEnabled(string exePath)
    {
        if (!IsWindows) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var value = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(value)) return false;
            return string.Equals(Normalize(value), Normalize(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(string exePath, bool enabled)
    {
        if (!IsWindows) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key == null) throw new InvalidOperationException("无法打开当前用户启动项注册表");
        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("程序路径无效", nameof(exePath));
            key.SetValue(ValueName, "\"" + exePath + "\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, false);
        }
    }
}
