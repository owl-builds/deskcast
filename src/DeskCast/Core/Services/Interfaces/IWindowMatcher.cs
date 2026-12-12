using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IWindowMatcher
{
    IReadOnlyDictionary<Guid, OpenWindowInfo> Match(
        IReadOnlyList<WindowSnapshot> entries,
        IReadOnlyList<OpenWindowInfo> openWindows);
}
