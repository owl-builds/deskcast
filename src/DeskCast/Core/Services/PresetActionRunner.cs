using System.Diagnostics;
using System.IO;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Безопасный запуск дополнительных действий пресета (URL и команды/программы).
/// </summary>
public sealed class PresetActionRunner : IPresetActionRunner
{
    private readonly IAppLogger _logger;
    private readonly Func<ProcessStartInfo, bool> _processStarter;

    public PresetActionRunner(IAppLogger logger, Func<ProcessStartInfo, bool>? processStarter = null)
    {
        _logger = logger;
        _processStarter = processStarter ?? DefaultStartProcess;
    }

    public PresetActionExecutionReport RunActions(IEnumerable<PresetAction> actions)
    {
        int executed = 0;
        var errors = new List<string>();

        foreach (PresetAction action in actions)
        {
            if (!action.IsEnabled)
            {
                continue;
            }

            try
            {
                if (action.Kind == PresetActionKind.OpenUrl)
                {
                    if (!TryNormalizeHttpUrl(action.Target, out string normalizedUrl, out string? urlError))
                    {
                        string msg = urlError ?? $"Некорректная ссылка: {action.Target}";
                        _logger.Warn($"Действие OpenUrl пропущено: {msg}");
                        errors.Add(msg);
                        continue;
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = normalizedUrl,
                        UseShellExecute = true
                    };
                    if (!_processStarter(psi))
                    {
                        string msg = $"Не удалось открыть ссылку: {normalizedUrl}";
                        _logger.Warn(msg);
                        errors.Add(msg);
                        continue;
                    }

                    _logger.Info($"Открыта ссылка пресета: {normalizedUrl}");
                    executed++;
                }
                else if (action.Kind == PresetActionKind.RunCommand)
                {
                    if (!TryValidateCommandTarget(action.Target, out string target, out string? cmdError))
                    {
                        string msg = cmdError ?? $"Некорректная команда: {action.Target}";
                        _logger.Warn($"Действие RunCommand пропущено: {msg}");
                        errors.Add(msg);
                        continue;
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = target,
                        Arguments = action.Arguments?.Trim() ?? string.Empty,
                        UseShellExecute = true
                    };

                    if (File.Exists(target))
                    {
                        string? dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrWhiteSpace(dir))
                        {
                            psi.WorkingDirectory = dir;
                        }
                    }

                    if (!_processStarter(psi))
                    {
                        string msg = $"Не удалось запустить: {target}";
                        _logger.Warn(msg);
                        errors.Add(msg);
                        continue;
                    }

                    _logger.Info($"Выполнена команда пресета: {target}");
                    executed++;
                }
            }
            catch (Exception ex)
            {
                string msg = $"Ошибка действия «{action.DisplayTitle}»: {ex.Message}";
                _logger.Error(msg, ex);
                errors.Add(msg);
            }
        }

        return new PresetActionExecutionReport(executed, errors);
    }

    public static bool TryNormalizeHttpUrl(string? rawUrl, out string normalizedUrl, out string? error)
    {
        normalizedUrl = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "Укажите адрес сайта.";
            return false;
        }

        string candidate = rawUrl.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            candidate = "https://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "Укажите корректный адрес сайта (http:// или https://).";
            return false;
        }

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    public static bool TryValidateCommandTarget(string? rawTarget, out string target, out string? error)
    {
        target = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            error = "Укажите путь к программе, файлу или команду.";
            return false;
        }

        target = rawTarget.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(target))
        {
            error = "Укажите путь к программе, файлу или команду.";
            return false;
        }

        return true;
    }

    private static bool DefaultStartProcess(ProcessStartInfo startInfo)
    {
        using Process? proc = Process.Start(startInfo);
        return proc is not null || startInfo.UseShellExecute;
    }
}
