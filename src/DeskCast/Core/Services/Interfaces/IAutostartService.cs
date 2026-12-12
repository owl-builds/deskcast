namespace DeskCast.Core.Services.Interfaces;

public interface IAutostartService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
