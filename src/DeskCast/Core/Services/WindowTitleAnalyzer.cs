using System.Text.RegularExpressions;

namespace DeskCast.Core.Services;

/// <summary>
/// Чистый анализатор заголовков окон и аргументов командной строки (профили браузеров, проекты IDE).
/// </summary>
public static partial class WindowTitleAnalyzer
{
    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "brave",
        "vivaldi",
        "opera",
        "browser",
        "yandex",
        "firefox"
    };

    private static readonly HashSet<string> JetBrainsProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "rider64",
        "idea64",
        "pycharm64",
        "webstorm64",
        "clion64",
        "goland64",
        "datagrip64",
        "phpstorm64",
        "rubymine64"
    };

    private static readonly HashSet<string> KnownAppSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Google Chrome",
        "Microsoft Edge",
        "Brave",
        "Vivaldi",
        "Opera",
        "Mozilla Firefox",
        "Visual Studio Code",
        "Antigravity",
        "Cursor",
        "Notepad",
        "Блокнот"
    };

    private static readonly string[] PrivateTitleMarkers =
    [
        "Инкогнито",
        "Incognito",
        "InPrivate",
        "Приватный просмотр",
        "Private Browsing",
        "Приватное окно"
    ];

    private static readonly string[] PrivateCommandLineFlags =
    [
        "--incognito",
        "--inprivate",
        "-private-window"
    ];

    private static readonly string[] TitleSeparators = [" - ", " — ", " – "];

    [GeneratedRegex(@"--profile-directory=(?:""([^""]+)""|([^\s""]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ProfileDirRegex();

    [GeneratedRegex(@"--user-data-dir=(?:""([^""]+)""|([^\s""]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UserDataDirRegex();

    [GeneratedRegex(@"(?:^|\s)(?:-P|--profile)\s+(?:""([^""]+)""|([^\s""]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex FirefoxProfileRegex();

    public static bool IsBrowserProcess(string? processName) =>
        !string.IsNullOrWhiteSpace(processName) && BrowserProcessNames.Contains(processName.Trim());

    public static bool DetectPrivateWindow(string? title, string? commandLine)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            foreach (string marker in PrivateTitleMarkers)
            {
                if (title.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(commandLine))
        {
            foreach (string flag in PrivateCommandLineFlags)
            {
                if (commandLine.Contains(flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static string BuildBrowserLaunchArguments(string? processName, string? processProfile, bool isPrivateWindow)
    {
        var args = new List<string>(3);
        string name = processName?.Trim() ?? string.Empty;

        if (string.Equals(name, "firefox", StringComparison.OrdinalIgnoreCase))
        {
            args.Add(isPrivateWindow ? "-private-window" : "-new-window");
            if (!string.IsNullOrWhiteSpace(processProfile))
            {
                args.Add(processProfile.Trim());
            }

            return string.Join(" ", args);
        }

        args.Add("--new-window");
        if (!string.IsNullOrWhiteSpace(processProfile))
        {
            args.Add(processProfile.Trim());
        }

        if (isPrivateWindow)
        {
            args.Add(string.Equals(name, "msedge", StringComparison.OrdinalIgnoreCase)
                ? "--inprivate"
                : "--incognito");
        }

        return string.Join(" ", args);
    }

    public static string? ExtractBrowserProfile(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        Match profileMatch = ProfileDirRegex().Match(commandLine);
        if (profileMatch.Success)
        {
            string value = profileMatch.Groups[1].Success ? profileMatch.Groups[1].Value : profileMatch.Groups[2].Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Contains(' ') ? $"--profile-directory=\"{value}\"" : $"--profile-directory={value}";
            }
        }

        Match userDataMatch = UserDataDirRegex().Match(commandLine);
        if (userDataMatch.Success)
        {
            string value = userDataMatch.Groups[1].Success ? userDataMatch.Groups[1].Value : userDataMatch.Groups[2].Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Contains(' ') ? $"--user-data-dir=\"{value}\"" : $"--user-data-dir={value}";
            }
        }

        Match ffMatch = FirefoxProfileRegex().Match(commandLine);
        if (ffMatch.Success)
        {
            string value = ffMatch.Groups[1].Success ? ffMatch.Groups[1].Value : ffMatch.Groups[2].Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Contains(' ') ? $"-P \"{value}\"" : $"-P {value}";
            }
        }

        return null;
    }

    public static string ExtractContextPattern(string? title, string? processName = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        string[] segments = SplitSegments(title);
        if (segments.Length >= 3)
        {
            // Для IDE и браузеров ("File - Project - VS Code" / "Tab - Profile - Chrome") берём предпоследний сегмент.
            return segments[^2];
        }

        if (segments.Length == 2)
        {
            if (!string.IsNullOrWhiteSpace(processName) && JetBrainsProcessNames.Contains(processName.Trim()))
            {
                return segments[0];
            }

            if (KnownAppSuffixes.Contains(segments[1]))
            {
                return segments[0];
            }

            return segments[1];
        }

        string trimmed = title.Trim();
        return trimmed.Length > 40 ? trimmed[..40].Trim() : trimmed;
    }

    public static string[] SplitSegments(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return [];
        }

        return title
            .Split(TitleSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();
    }
}
