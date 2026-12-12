using System.IO;
using System.Text;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Потокобезопасный файловый логгер с ротацией в %AppData%\DeskCast\logs\.
/// </summary>
public sealed class AppLogger : IAppLogger
{
    private const long MaxLogSizeBytes = 2 * 1024 * 1024;
    private readonly object _sync = new();

    public string LogFilePath { get; }

    public AppLogger(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskCast")
            : baseDirectory;

        string logsDir = Path.Combine(root, "logs");
        Directory.CreateDirectory(logsDir);
        LogFilePath = Path.Combine(logsDir, "deskcast.log");
    }

    public void Debug(string message)
    {
        System.Diagnostics.Debug.WriteLine($"[DeskCast.DEBUG] {message}");
        Write("DEBUG", message);
    }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null)
    {
        string full = exception is null
            ? message
            : $"{message} | {exception.GetType().Name}: {exception.Message}\n{exception.StackTrace}";
        Write("ERROR", full);
    }

    private void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
        lock (_sync)
        {
            try
            {
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxLogSizeBytes)
                {
                    string archivePath = Path.Combine(
                        Path.GetDirectoryName(LogFilePath)!,
                        "deskcast.prev.log");
                    File.Move(LogFilePath, archivePath, overwrite: true);
                }

                File.AppendAllText(LogFilePath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DeskCast.AppLogger] Ошибка записи лога: {ex.Message}");
            }
        }
    }
}
