using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class TitleButtonVisibilityRulesTests
{
    private static TitleButtonWindowContext CreateValidContext() => new()
    {
        IsFeatureEnabled = true,
        IsSuspended = false,
        MonitorCount = 2,
        IsMoveSizeActive = false,
        IsNotificationStateBlocking = false,
        IsOwnProcess = false,
        IsVisible = true,
        IsMinimized = false,
        IsCloaked = false,
        IsToolWindow = false,
        IsNoActivate = false,
        HasOwnerWithoutAppWindow = false,
        HasCaption = true,
        HasThickFrame = true,
        IsMaximized = false,
        IsTargetElevated = false,
        IsCurrentProcessElevated = false,
        ClassName = "Chrome_WidgetWin_1",
        ProcessName = "browser",
        RawBounds = new WindowRect(100, 100, 1000, 700),
        VisibleBounds = new WindowRect(107, 100, 986, 693),
        MonitorBounds = new WindowRect(0, 0, 1920, 1080),
        MonitorWorkArea = new WindowRect(0, 0, 1920, 1040),
        ScaleFactor = 1.0,
        ExcludedProcesses = Array.Empty<string>()
    };

    [Fact]
    public void ShouldShowButton_ReturnsTrueForValidWindow()
    {
        Assert.True(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext()));
    }

    [Fact]
    public void ShouldShowButton_ReturnsFalseForSingleMonitorMoveSizeOrNotificationBlock()
    {
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with { MonitorCount = 1 }));
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with { IsMoveSizeActive = true }));
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with { IsNotificationStateBlocking = true }));
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with { IsSuspended = true }));
    }

    [Fact]
    public void ShouldShowButton_RespectsUipiElevation()
    {
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with
        {
            IsTargetElevated = true,
            IsCurrentProcessElevated = false
        }));

        Assert.True(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with
        {
            IsTargetElevated = true,
            IsCurrentProcessElevated = true
        }));
    }

    [Fact]
    public void ShouldShowButton_HidesOnBorderlessFullscreenAndExcludedProcesses()
    {
        var fullscreen = CreateValidContext() with
        {
            RawBounds = new WindowRect(0, 0, 1920, 1080),
            VisibleBounds = new WindowRect(0, 0, 1920, 1080),
            HasCaption = false,
            HasThickFrame = false
        };
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(fullscreen));

        var excluded = CreateValidContext() with
        {
            ProcessName = "Telegram",
            ExcludedProcesses = ["telegram.exe"]
        };
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(excluded));
    }

    [Fact]
    public void ShouldShowButton_HidesOnSystemClasses()
    {
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with { ClassName = "Shell_TrayWnd" }));
        Assert.False(TitleButtonVisibilityRules.ShouldShowButton(CreateValidContext() with { ClassName = "Progman" }));
    }
}
