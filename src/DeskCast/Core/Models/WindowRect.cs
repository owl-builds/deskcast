using System.Text.Json.Serialization;

namespace DeskCast.Core.Models;

/// <summary>
/// Прямоугольник окна или области экрана в физических пикселях.
/// </summary>
public sealed class WindowRect
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    [JsonIgnore]
    public int Right => Left + Width;

    [JsonIgnore]
    public int Bottom => Top + Height;

    [JsonIgnore]
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public WindowRect()
    {
    }

    public WindowRect(int left, int top, int width, int height)
    {
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public static WindowRect FromEdges(int left, int top, int right, int bottom)
    {
        return new WindowRect(left, top, right - left, bottom - top);
    }

    public WindowRect Clone()
    {
        return new WindowRect(Left, Top, Width, Height);
    }

    public override string ToString()
    {
        return $"{Left}, {Top}, {Width}x{Height}";
    }
}
