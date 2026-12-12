using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class WindowMatcherTests
{
    private readonly WindowMatcher _matcher = new();

    [Fact]
    public void Match_DistinguishesMultipleWindowsOfSameProcess_OneToOne()
    {
        var entryWork = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Apps\chrome.exe",
            ClassName = "Chrome_WidgetWin_1",
            Title = "Work - Google Chrome",
            TitleMatchPattern = "Work",
            MatchOrder = 0
        };

        var entryDocs = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Apps\chrome.exe",
            ClassName = "Chrome_WidgetWin_1",
            Title = "Docs - Google Chrome",
            TitleMatchPattern = "Docs",
            MatchOrder = 1
        };

        var winDocs = new OpenWindowInfo
        {
            Hwnd = 0x1001,
            ProcessPath = @"C:\Apps\chrome.exe",
            ClassName = "Chrome_WidgetWin_1",
            Title = "Docs - Google Chrome",
            MatchOrder = 0
        };

        var winWork = new OpenWindowInfo
        {
            Hwnd = 0x1002,
            ProcessPath = @"C:\Apps\chrome.exe",
            ClassName = "Chrome_WidgetWin_1",
            Title = "Work - Google Chrome",
            MatchOrder = 1
        };

        var matched = _matcher.Match([entryWork, entryDocs], [winDocs, winWork]);

        Assert.Equal(2, matched.Count);
        Assert.Equal((nint)0x1002, matched[entryWork.Id].Hwnd);
        Assert.Equal((nint)0x1001, matched[entryDocs.Id].Hwnd);
    }

    [Fact]
    public void Match_MatchesUwpByAppUserModelId()
    {
        var entry = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            AppUserModelId = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
            ProcessPath = @"C:\Program Files\WindowsApps\Terminal\wt.exe",
            Title = "PowerShell"
        };

        var open = new OpenWindowInfo
        {
            Hwnd = 0x2001,
            AppUserModelId = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
            ProcessPath = string.Empty,
            Title = "PowerShell 7"
        };

        var matched = _matcher.Match([entry], [open]);

        Assert.Single(matched);
        Assert.Equal((nint)0x2001, matched[entry.Id].Hwnd);
    }

    [Fact]
    public void Match_PrioritizesExplorerPath_ForMultipleExplorerWindows()
    {
        var entryDocs = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Windows\explorer.exe",
            ClassName = "CabinetWClass",
            Title = "Документы",
            ExplorerPath = @"D:\Projects\Docs\",
            MatchOrder = 0
        };

        var entryMedia = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Windows\explorer.exe",
            ClassName = "CabinetWClass",
            Title = "Медиа",
            ExplorerPath = @"D:\Projects\Media",
            MatchOrder = 1
        };

        var openMedia = new OpenWindowInfo
        {
            Hwnd = 0x3001,
            ProcessPath = @"C:\Windows\explorer.exe",
            ClassName = "CabinetWClass",
            Title = "Media - Проводник",
            ExplorerPath = @"d:\projects\media\",
            MatchOrder = 0
        };

        var openDocs = new OpenWindowInfo
        {
            Hwnd = 0x3002,
            ProcessPath = @"C:\Windows\explorer.exe",
            ClassName = "CabinetWClass",
            Title = "Docs - Проводник",
            ExplorerPath = @"D:\Projects\Docs",
            MatchOrder = 1
        };

        var matched = _matcher.Match([entryDocs, entryMedia], [openMedia, openDocs]);

        Assert.Equal(2, matched.Count);
        Assert.Equal((nint)0x3002, matched[entryDocs.Id].Hwnd);
        Assert.Equal((nint)0x3001, matched[entryMedia.Id].Hwnd);
    }

    [Fact]
    public void Match_DistinguishesBrowserProfiles_ByProcessProfile()
    {
        var entryWork = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Apps\chrome.exe",
            ProcessProfile = "--profile-directory=Profile 1",
            Title = "Новая вкладка - Google Chrome",
            MatchOrder = 0
        };

        var entryPersonal = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Apps\chrome.exe",
            ProcessProfile = "--profile-directory=Default",
            Title = "Новая вкладка - Google Chrome",
            MatchOrder = 1
        };

        var openPersonal = new OpenWindowInfo
        {
            Hwnd = 0x4001,
            ProcessPath = @"C:\Apps\chrome.exe",
            ProcessProfile = "--profile-directory=Default",
            Title = "Почта - Google Chrome",
            MatchOrder = 0
        };

        var openWork = new OpenWindowInfo
        {
            Hwnd = 0x4002,
            ProcessPath = @"C:\Apps\chrome.exe",
            ProcessProfile = "--profile-directory=Profile 1",
            Title = "Jira - Google Chrome",
            MatchOrder = 1
        };

        var matched = _matcher.Match([entryWork, entryPersonal], [openPersonal, openWork]);

        Assert.Equal(2, matched.Count);
        Assert.Equal((nint)0x4002, matched[entryWork.Id].Hwnd);
        Assert.Equal((nint)0x4001, matched[entryPersonal.Id].Hwnd);
    }

    [Fact]
    public void Match_DistinguishesIdeProjects_EvenWhenActiveFileChanged()
    {
        var entryAlpha = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Apps\Code.exe",
            Title = "Program.cs - AlphaProject - Visual Studio Code",
            TitleMatchPattern = "AlphaProject",
            MatchOrder = 0
        };

        var entryBeta = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Apps\Code.exe",
            Title = "README.md - BetaProject - Visual Studio Code",
            TitleMatchPattern = "BetaProject",
            MatchOrder = 1
        };

        var openBeta = new OpenWindowInfo
        {
            Hwnd = 0x5001,
            ProcessPath = @"C:\Apps\Code.exe",
            Title = "Index.ts - BetaProject - Visual Studio Code",
            MatchOrder = 0
        };

        var openAlpha = new OpenWindowInfo
        {
            Hwnd = 0x5002,
            ProcessPath = @"C:\Apps\Code.exe",
            Title = "Startup.cs - AlphaProject - Visual Studio Code",
            MatchOrder = 1
        };

        var matched = _matcher.Match([entryAlpha, entryBeta], [openBeta, openAlpha]);

        Assert.Equal(2, matched.Count);
        Assert.Equal((nint)0x5002, matched[entryAlpha.Id].Hwnd);
        Assert.Equal((nint)0x5001, matched[entryBeta.Id].Hwnd);
    }

    [Fact]
    public void Match_IdenticalWindows_IsDeterministicRegardlessOfOpenWindowOrder()
    {
        var entry0 = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Windows\notepad.exe",
            Title = "Безымянный — Блокнот",
            MatchOrder = 0
        };

        var entry1 = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessPath = @"C:\Windows\notepad.exe",
            Title = "Безымянный — Блокнот",
            MatchOrder = 1
        };

        var open0 = new OpenWindowInfo
        {
            Hwnd = 0x6001,
            ProcessPath = @"C:\Windows\notepad.exe",
            Title = "Безымянный — Блокнот",
            MatchOrder = 0
        };

        var open1 = new OpenWindowInfo
        {
            Hwnd = 0x6002,
            ProcessPath = @"C:\Windows\notepad.exe",
            Title = "Безымянный — Блокнот",
            MatchOrder = 1
        };

        var matchedReversed = _matcher.Match([entry0, entry1], [open1, open0]);

        Assert.Equal((nint)0x6001, matchedReversed[entry0.Id].Hwnd);
        Assert.Equal((nint)0x6002, matchedReversed[entry1.Id].Hwnd);
    }

    [Fact]
    public void Match_SeparatesNormalAndPrivateBrowserWindows_WithoutCrossCapture()
    {
        var entryNormal = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessName = "browser",
            ProcessPath = @"C:\Apps\browser.exe",
            Title = "Главная — Яндекс Браузер",
            IsPrivateWindow = false,
            MatchOrder = 0
        };

        var entryPrivate = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            ProcessName = "browser",
            ProcessPath = @"C:\Apps\browser.exe",
            Title = "Инкогнито — Яндекс Браузер",
            IsPrivateWindow = true,
            MatchOrder = 1
        };

        // Открыто только обычное окно — приватная запись не должна его перехватывать.
        var openNormalOnly = new OpenWindowInfo
        {
            Hwnd = 0x7001,
            ProcessName = "browser",
            ProcessPath = @"C:\Apps\browser.exe",
            Title = "Другая вкладка — Яндекс Браузер",
            IsPrivateWindow = false,
            MatchOrder = 0
        };

        var matched = _matcher.Match([entryNormal, entryPrivate], [openNormalOnly]);

        Assert.Single(matched);
        Assert.Equal((nint)0x7001, matched[entryNormal.Id].Hwnd);
        Assert.False(matched.ContainsKey(entryPrivate.Id));
    }
}
