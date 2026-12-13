namespace DeskCast.Core.Services.Interfaces;

public interface IAppLogger
{
    string LogFilePath { get; }
    bool VerboseEnabled { get; set; }
    void Debug(string message);
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}
