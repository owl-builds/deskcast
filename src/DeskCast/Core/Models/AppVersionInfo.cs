using System.Reflection;

namespace DeskCast.Core.Models;

/// <summary>
/// Хелпер получения текущей версии приложения и корректного сравнения SemVer-строк.
/// </summary>
public static class AppVersionInfo
{
    private const string FallbackVersion = "1.1.0";

    /// <summary>
    /// Текущая версия приложения в формате Major.Minor.Patch.
    /// </summary>
    public static string CurrentVersion { get; } = ResolveCurrentVersion();

    /// <summary>
    /// Текущая версия для отображения пользователю (например, v1.1.0).
    /// </summary>
    public static string CurrentDisplayVersion => $"v{CurrentVersion}";

    /// <summary>
    /// Пытается разобрать строку версии (игнорируя префикс v и суффиксы сборки/пререлиза)
    /// в нормализованный объект <see cref="Version"/> с тремя компонентами (Major.Minor.Build).
    /// </summary>
    public static bool TryParse(string? versionText, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(versionText))
        {
            return false;
        }

        string cleaned = versionText.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..].TrimStart();
        }

        int suffixIndex = cleaned.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
        {
            cleaned = cleaned[..suffixIndex];
        }

        if (!Version.TryParse(cleaned, out Version? parsed))
        {
            return false;
        }

        int major = Math.Max(0, parsed.Major);
        int minor = Math.Max(0, parsed.Minor);
        int build = parsed.Build >= 0 ? parsed.Build : 0;
        version = new Version(major, minor, build);
        return true;
    }

    /// <summary>
    /// Возвращает нормализованную строку вида Major.Minor.Patch или исходную очищенную строку, если разбор не удался.
    /// </summary>
    public static string Normalize(string? versionText)
    {
        if (TryParse(versionText, out Version parsed))
        {
            return $"{parsed.Major}.{parsed.Minor}.{parsed.Build}";
        }

        return versionText?.Trim().TrimStart('v', 'V') ?? string.Empty;
    }

    /// <summary>
    /// Сравнивает две версии в формате SemVer.
    /// </summary>
    public static int Compare(string? left, string? right)
    {
        bool leftOk = TryParse(left, out Version leftVersion);
        bool rightOk = TryParse(right, out Version rightVersion);

        if (leftOk && rightOk)
        {
            return leftVersion.CompareTo(rightVersion);
        }

        if (leftOk)
        {
            return 1;
        }

        if (rightOk)
        {
            return -1;
        }

        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Возвращает true, если <paramref name="candidate"/> строго новее <paramref name="current"/>.
    /// </summary>
    public static bool IsNewer(string? candidate, string? current) => Compare(candidate, current) > 0;

    /// <summary>
    /// Возвращает true, если две строки представляют одну и ту же версию.
    /// </summary>
    public static bool AreSame(string? left, string? right) => Compare(left, right) == 0;

    private static string ResolveCurrentVersion()
    {
        Assembly assembly = typeof(AppVersionInfo).Assembly;

        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (TryParse(infoVersion, out Version parsedInfo))
        {
            return $"{parsedInfo.Major}.{parsedInfo.Minor}.{parsedInfo.Build}";
        }

        Version? assemblyVersion = assembly.GetName().Version;
        if (assemblyVersion is not null)
        {
            int build = assemblyVersion.Build >= 0 ? assemblyVersion.Build : 0;
            return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{build}";
        }

        return FallbackVersion;
    }
}
