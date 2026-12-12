using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Детерминированный скоринг сопоставления сохранённых записей пресета и открытых окон 1-к-1.
/// </summary>
public sealed class WindowMatcher : IWindowMatcher
{
    public IReadOnlyDictionary<Guid, OpenWindowInfo> Match(
        IReadOnlyList<WindowSnapshot> entries,
        IReadOnlyList<OpenWindowInfo> openWindows)
    {
        var result = new Dictionary<Guid, OpenWindowInfo>();
        var usedHandles = new HashSet<nint>();

        var scoredPairs = new List<(WindowSnapshot Entry, OpenWindowInfo Window, int Score)>();

        foreach (WindowSnapshot entry in entries)
        {
            if (!entry.IsEnabled)
            {
                continue;
            }

            foreach (OpenWindowInfo window in openWindows)
            {
                if (!IsProcessMatch(entry, window))
                {
                    continue;
                }

                int score = CalculateScore(entry, window);
                scoredPairs.Add((entry, window, score));
            }
        }

        foreach (var pair in scoredPairs
                     .OrderByDescending(p => p.Score)
                     .ThenBy(p => Math.Abs(p.Entry.MatchOrder - p.Window.MatchOrder))
                     .ThenBy(p => p.Entry.MatchOrder)
                     .ThenBy(p => p.Window.MatchOrder))
        {
            if (pair.Score < 0 || result.ContainsKey(pair.Entry.Id) || usedHandles.Contains(pair.Window.Hwnd))
            {
                continue;
            }

            result[pair.Entry.Id] = pair.Window;
            usedHandles.Add(pair.Window.Hwnd);
        }

        return result;
    }

    public static bool IsProcessMatch(WindowSnapshot entry, OpenWindowInfo window)
    {
        if (!string.IsNullOrWhiteSpace(entry.AppUserModelId))
        {
            return string.Equals(entry.AppUserModelId, window.AppUserModelId, StringComparison.OrdinalIgnoreCase);
        }

        if (string.IsNullOrWhiteSpace(entry.ProcessPath) || string.IsNullOrWhiteSpace(window.ProcessPath))
        {
            return false;
        }

        return string.Equals(entry.ProcessPath, window.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeExplorerPath(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.Length > 3)
        {
            trimmed = trimmed.TrimEnd('\\', '/');
        }

        return trimmed;
    }

    private static int CalculateScore(WindowSnapshot entry, OpenWindowInfo window)
    {
        int score = 10; // Базовый балл за совпадение процесса / AppUserModelId.

        if (!string.IsNullOrWhiteSpace(entry.ExplorerPath) &&
            !string.IsNullOrWhiteSpace(window.ExplorerPath) &&
            string.Equals(
                NormalizeExplorerPath(entry.ExplorerPath),
                NormalizeExplorerPath(window.ExplorerPath),
                StringComparison.OrdinalIgnoreCase))
        {
            score += 120;
        }

        if (entry.IsPrivateWindow || window.IsPrivateWindow || WindowTitleAnalyzer.IsBrowserProcess(entry.ProcessName))
        {
            score += entry.IsPrivateWindow == window.IsPrivateWindow ? 90 : -150;
        }

        if (!string.IsNullOrWhiteSpace(entry.ProcessProfile) &&
            !string.IsNullOrWhiteSpace(window.ProcessProfile))
        {
            score += string.Equals(entry.ProcessProfile, window.ProcessProfile, StringComparison.OrdinalIgnoreCase)
                ? 90
                : -30;
        }

        if (!string.IsNullOrWhiteSpace(entry.Title) &&
            string.Equals(entry.Title, window.Title, StringComparison.OrdinalIgnoreCase))
        {
            score += 100;
        }
        else if (!string.IsNullOrWhiteSpace(entry.TitleMatchPattern) &&
                 IsTitlePatternMatch(entry.TitleMatchPattern, window.Title))
        {
            score += 60;
        }

        if (!string.IsNullOrWhiteSpace(entry.ClassName) &&
            string.Equals(entry.ClassName, window.ClassName, StringComparison.OrdinalIgnoreCase))
        {
            score += 20;
        }

        if (entry.MatchOrder == window.MatchOrder)
        {
            score += 15;
        }

        return score;
    }

    private static bool IsTitlePatternMatch(string pattern, string windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
        {
            return false;
        }

        if (windowTitle.Contains(pattern, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string[] segments = WindowTitleAnalyzer.SplitSegments(windowTitle);
        return segments.Any(seg => string.Equals(seg, pattern, StringComparison.OrdinalIgnoreCase));
    }
}
