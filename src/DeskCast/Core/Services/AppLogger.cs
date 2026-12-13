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
    private const int RotationCheckInterval = 100;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _sync = new();
    private int _writesSinceSizeCheck;
    private long _estimatedBytesWritten;
    private bool _sizeInitialized;

    public string LogFilePath { get; }

#if DEBUG
    public bool VerboseEnabled { get; set; } = true;
#else
    public bool VerboseEnabled { get; set; }
#endif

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
        if (!VerboseEnabled)
        {
            return;
        }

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
        int lineBytes = Utf8NoBom.GetByteCount(line);

        lock (_sync)
        {
            try
            {
                if (!_sizeInitialized)
                {
                    _estimatedBytesWritten = File.Exists(LogFilePath) ? new FileInfo(LogFilePath).Length : 0;
                    _sizeInitialized = true;
                }

                _writesSinceSizeCheck++;
                bool shouldCheckRotation = _estimatedBytesWritten + lineBytes > MaxLogSizeBytes ||
                                           _writesSinceSizeCheck >= RotationCheckInterval;

                if (shouldCheckRotation)
                {
                    _writesSinceSizeCheck = 0;
                    if (File.Exists(LogFilePath))
                    {
                        long actualSize = new FileInfo(LogFilePath).Length;
                        if (actualSize > MaxLogSizeBytes)
                        {
                            string archivePath = Path.Combine(
                                Path.GetDirectoryName(LogFilePath)!,
                                "deskcast.prev.log");
                            File.Move(LogFilePath, archivePath, overwrite: true);
                            _estimatedBytesWritten = 0;
                        }
                        else
                        {
                            _estimatedBytesWritten = actualSize;
                        }
                    }
                    else
                    {
                        _estimatedBytesWritten = 0;
                    }
                }

                File.AppendAllText(LogFilePath, line, Utf8NoBom);
                _estimatedBytesWritten += lineBytes;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DeskCast.AppLogger] Ошибка записи лога: {ex.Message}");
            }
        }
    }
}
