namespace DeskCast.Core.Models;

/// <summary>
/// Информация об активном устройстве вывода звука Windows.
/// </summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);
