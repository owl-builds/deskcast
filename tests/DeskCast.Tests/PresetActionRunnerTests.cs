using System.Diagnostics;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class PresetActionRunnerTests
{
    private sealed class NullLogger : IAppLogger
    {
        public string LogFilePath => string.Empty;
        public bool VerboseEnabled { get; set; }
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }

    [Theory]
    [InlineData("https://github.com/dotnet/runtime", true, "https://github.com/dotnet/runtime")]
    [InlineData("example.com/docs", true, "https://example.com/docs")]
    [InlineData("http://localhost:5000/test", true, "http://localhost:5000/test")]
    [InlineData("ftp://example.com/file", false, "")]
    [InlineData("javascript:alert(1)", false, "")]
    [InlineData("   ", false, "")]
    public void TryNormalizeHttpUrl_ValidatesStrictlyHttpAndHttps(string input, bool expectedOk, string expectedUrl)
    {
        bool ok = PresetActionRunner.TryNormalizeHttpUrl(input, out string normalized, out string? error);

        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedUrl, normalized);
            Assert.Null(error);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    [Fact]
    public void RunActions_ExecutesEnabledActions_SetsWorkingDirectory_AndIsolatesErrors()
    {
        var started = new List<ProcessStartInfo>();
        string existingExe = Environment.ProcessPath!;

        var runner = new PresetActionRunner(new NullLogger(), psi =>
        {
            if (psi.FileName.Contains("fail.example", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("simulated launch failure");
            }

            started.Add(psi);
            return true;
        });

        var actions = new List<PresetAction>
        {
            new() { IsEnabled = true, Kind = PresetActionKind.OpenUrl, Target = "github.com" },
            new() { IsEnabled = false, Kind = PresetActionKind.OpenUrl, Target = "https://disabled.example" },
            new() { IsEnabled = true, Kind = PresetActionKind.OpenUrl, Target = "https://fail.example" },
            new() { IsEnabled = true, Kind = PresetActionKind.RunCommand, Target = existingExe, Arguments = "--version" }
        };

        PresetActionExecutionReport report = runner.RunActions(actions);

        Assert.Equal(2, report.ExecutedCount);
        Assert.Single(report.Errors);
        Assert.Equal(2, started.Count);
        Assert.Equal("https://github.com/", started[0].FileName);
        Assert.True(started[0].UseShellExecute);

        Assert.Equal(existingExe, started[1].FileName);
        Assert.Equal("--version", started[1].Arguments);
        Assert.Equal(System.IO.Path.GetDirectoryName(existingExe), started[1].WorkingDirectory);
    }
}
