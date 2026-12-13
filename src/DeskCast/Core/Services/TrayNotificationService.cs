using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Показывает нативные системные уведомления Windows из области уведомлений через Shell_NotifyIconW.
/// </summary>
public sealed class TrayNotificationService : ITrayNotificationService
{
    private const uint TrayCallbackMessage = NativeConstants.WM_APP + 0x42;
    private const uint NotificationIconId = 9001;

    private readonly IAppLogger _logger;
    private HwndSource? _hwndSource;
    private nint _trayIconHandle;
    private Action? _pendingClickAction;
    private DispatcherTimer? _cleanupTimer;
    private bool _iconActive;
    private int _disposedFlag;

    public TrayNotificationService(IAppLogger logger)
    {
        _logger = logger;
    }

    public bool CanShowNotifications()
    {
        try
        {
            int hr = NativeMethods.SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state);
            return hr == NativeConstants.ERROR_SUCCESS &&
                   state == QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS;
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось проверить состояние уведомлений Windows: {ex.Message}");
            return true;
        }
    }

    public void ShowNotification(string title, string message, Action? onClick = null)
    {
        if (Volatile.Read(ref _disposedFlag) != 0)
        {
            return;
        }

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ShowNotification(title, message, onClick));
            return;
        }

        try
        {
            EnsureHwndAndIcon();
            if (_hwndSource is null || _hwndSource.Handle == nint.Zero)
            {
                return;
            }

            _pendingClickAction = onClick;

            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _hwndSource.Handle,
                uID = NotificationIconId,
                uFlags = NativeConstants.NIF_MESSAGE | NativeConstants.NIF_ICON | NativeConstants.NIF_TIP | NativeConstants.NIF_INFO,
                uCallbackMessage = TrayCallbackMessage,
                hIcon = _trayIconHandle,
                szTip = "DeskCast",
                szInfoTitle = Truncate(title, 63),
                szInfo = Truncate(message, 255),
                dwInfoFlags = NativeConstants.NIIF_INFO | NativeConstants.NIIF_NOSOUND
            };

            uint action = _iconActive ? NativeConstants.NIM_MODIFY : NativeConstants.NIM_ADD;
            if (!NativeMethods.Shell_NotifyIconW(action, ref nid))
            {
                // Если значок был потерян (например, перезапуск Explorer), пробуем добавить заново.
                if (_iconActive)
                {
                    _iconActive = false;
                    if (!NativeMethods.Shell_NotifyIconW(NativeConstants.NIM_ADD, ref nid))
                    {
                        _logger.Warn("Shell_NotifyIconW не смог показать уведомление в трее.");
                        return;
                    }
                }
                else
                {
                    _logger.Warn("Shell_NotifyIconW не смог зарегистрировать уведомление в трее.");
                    return;
                }
            }

            _iconActive = true;
            RestartCleanupTimer();
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка при показе уведомления в трее", ex);
        }
    }

    private void EnsureHwndAndIcon()
    {
        if (_hwndSource is null)
        {
            var parameters = new HwndSourceParameters("DeskCast_TrayNotificationSink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ExtendedWindowStyle = 0
            };

            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);
        }

        if (_trayIconHandle == nint.Zero)
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                uint extracted = NativeMethods.ExtractIconExW(processPath, 0, out nint largeIcon, out nint smallIcon, 1);
                if (extracted > 0)
                {
                    if (smallIcon != nint.Zero)
                    {
                        _trayIconHandle = smallIcon;
                        if (largeIcon != nint.Zero)
                        {
                            NativeMethods.DestroyIcon(largeIcon);
                        }
                    }
                    else if (largeIcon != nint.Zero)
                    {
                        _trayIconHandle = largeIcon;
                    }
                }
            }
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == TrayCallbackMessage)
        {
            int notifyEvent = (int)(lParam.ToInt64() & 0xFFFF);
            if (notifyEvent == NativeConstants.NIN_BALLOONUSERCLICK)
            {
                handled = true;
                Action? action = _pendingClickAction;
                RemoveActiveIcon();
                action?.Invoke();
            }
            else if (notifyEvent == NativeConstants.NIN_BALLOONTIMEOUT ||
                     notifyEvent == NativeConstants.NIN_BALLOONHIDE)
            {
                handled = true;
                RemoveActiveIcon();
            }
        }

        return nint.Zero;
    }

    private void RestartCleanupTimer()
    {
        _cleanupTimer?.Stop();
        _cleanupTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _cleanupTimer.Tick -= OnCleanupTimerTick;
        _cleanupTimer.Tick += OnCleanupTimerTick;
        _cleanupTimer.Start();
    }

    private void OnCleanupTimerTick(object? sender, EventArgs e)
    {
        _cleanupTimer?.Stop();
        RemoveActiveIcon();
    }

    private void RemoveActiveIcon()
    {
        _cleanupTimer?.Stop();
        _pendingClickAction = null;

        if (!_iconActive || _hwndSource is null || _hwndSource.Handle == nint.Zero)
        {
            return;
        }

        try
        {
            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _hwndSource.Handle,
                uID = NotificationIconId
            };
            NativeMethods.Shell_NotifyIconW(NativeConstants.NIM_DELETE, ref nid);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось удалить временный значок уведомления трея: {ex.Message}");
        }
        finally
        {
            _iconActive = false;
        }
    }

    private static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
        {
            return;
        }

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownFinished)
        {
            if (dispatcher.CheckAccess())
            {
                DisposeUiResources();
            }
            else
            {
                try
                {
                    dispatcher.Invoke(DisposeUiResources);
                }
                catch (TaskCanceledException)
                {
                    // Диспетчер завершается синхронно с выходом приложения.
                }
                catch (OperationCanceledException)
                {
                    // Диспетчер остановлен во время завершения процесса.
                }
            }
        }
        else
        {
            DisposeUiResources();
        }
    }

    private void DisposeUiResources()
    {
        if (_cleanupTimer is not null)
        {
            _cleanupTimer.Stop();
            _cleanupTimer.Tick -= OnCleanupTimerTick;
            _cleanupTimer = null;
        }

        RemoveActiveIcon();

        if (_trayIconHandle != nint.Zero)
        {
            NativeMethods.DestroyIcon(_trayIconHandle);
            _trayIconHandle = nint.Zero;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
