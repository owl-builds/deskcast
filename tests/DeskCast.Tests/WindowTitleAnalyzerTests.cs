using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class WindowTitleAnalyzerTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe --profile-directory=""Profile 2"" --no-first-run", "--profile-directory=\"Profile 2\"")]
    [InlineData(@"C:\Program Files\Microsoft\Edge\Application\msedge.exe --profile-directory=Default", "--profile-directory=Default")]
    [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe -P work", "-P work")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", null)]
    public void ExtractBrowserProfile_ParsesExpectedProfileFlags(string cmdLine, string? expected)
    {
        string? actual = WindowTitleAnalyzer.ExtractBrowserProfile(cmdLine);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("MainViewModel.cs - DeskCast - Visual Studio Code", "Code", "DeskCast")]
    [InlineData("Документация - Работа - Google Chrome", "chrome", "Работа")]
    [InlineData("DeskCast – PresetApplier.cs", "rider64", "DeskCast")]
    [InlineData("Настройки - Блокнот", "notepad", "Настройки")]
    public void ExtractContextPattern_ExtractsProjectOrProfileSegment(string title, string processName, string expected)
    {
        string actual = WindowTitleAnalyzer.ExtractContextPattern(title, processName);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Новая вкладка — Яндекс Браузер (Инкогнито)", null, true)]
    [InlineData("New Incognito Tab - Google Chrome", null, true)]
    [InlineData("New InPrivate tab - Microsoft Edge", null, true)]
    [InlineData("Mozilla Firefox (Private Browsing)", null, true)]
    [InlineData("Рабочая вкладка — Яндекс Браузер", @"C:\Yandex\browser.exe --incognito", true)]
    [InlineData("Рабочая вкладка — Яндекс Браузер", @"C:\Yandex\browser.exe --profile-directory=Default", false)]
    public void DetectPrivateWindow_IdentifiesPrivateAndNormalBrowserWindows(string title, string? cmdLine, bool expected)
    {
        bool actual = WindowTitleAnalyzer.DetectPrivateWindow(title, cmdLine);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("browser", null, false, "--new-window")]
    [InlineData("browser", "--profile-directory=Default", true, "--new-window --profile-directory=Default --incognito")]
    [InlineData("msedge", null, true, "--new-window --inprivate")]
    [InlineData("firefox", "-P work", true, "-private-window -P work")]
    public void BuildBrowserLaunchArguments_BuildsExpectedFlags(string processName, string? profile, bool isPrivate, string expected)
    {
        string actual = WindowTitleAnalyzer.BuildBrowserLaunchArguments(processName, profile, isPrivate);
        Assert.Equal(expected, actual);
    }
}
