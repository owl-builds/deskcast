using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;
using Wpf.Ui.Controls;

namespace DeskCast.Views;

/// <summary>
/// Компактное диалоговое окно обновления DeskCast в стиле Fluent Dark.
/// </summary>
public partial class UpdateDialogWindow : FluentWindow
{
    private readonly IUpdateService _updateService;
    private readonly UpdateInfo _update;
    private readonly Func<bool> _isRestartMinimizedProvider;
    private readonly Func<Task> _prepareForExitAsync;

    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;
    private bool _installSucceeded;

    public UpdateDialogWindow(
        IUpdateService updateService,
        IThemeService themeService,
        UpdateInfo update,
        Func<bool> isRestartMinimizedProvider,
        Func<Task> prepareForExitAsync)
    {
        _updateService = updateService;
        _update = update;
        _isRestartMinimizedProvider = isRestartMinimizedProvider;
        _prepareForExitAsync = prepareForExitAsync;

        InitializeComponent();
        themeService.ApplyToWindow(this);

        VersionTransitionText.Text = $"v{_updateService.CurrentVersion} → {_update.DisplayVersion}";
        PackageSizeText.Text = _update.AssetSizeBytes > 0
            ? $"Размер файла: {FormatMegabytes(_update.AssetSizeBytes)} МБ"
            : "Автономный выпуск для Windows (x64)";
        ReleaseNotesText.Text = _update.ReleaseNotes;

        UpdateInstallBlockReason blockReason = _updateService.GetInstallBlockReason();
        if (blockReason != UpdateInstallBlockReason.None)
        {
            ApplyBlockedState(blockReason);
        }
    }

    private void ApplyBlockedState(UpdateInstallBlockReason reason)
    {
        UpdateNowButton.IsEnabled = false;
        OpenGitHubButton.Visibility = Visibility.Visible;
        StatusBannerBorder.Visibility = Visibility.Visible;
        StatusBannerText.Text = reason == UpdateInstallBlockReason.DevelopmentBuild
            ? "Автоматическая установка отключена в режиме разработки. Вы можете скачать релиз вручную со страницы GitHub."
            : "Нет прав на запись в папку с программой. Откройте страницу загрузки на GitHub, чтобы обновить файл вручную.";
    }

    private async void UpdateNowButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            return;
        }

        _isDownloading = true;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        StatusBannerBorder.Visibility = Visibility.Collapsed;
        DownloadProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;
        DownloadProgressText.Text = _update.AssetSizeBytes > 0
            ? $"Загрузка: 0,0 из {FormatMegabytes(_update.AssetSizeBytes)} МБ"
            : "Загрузка обновления...";

        UpdateNowButton.IsEnabled = false;
        LaterButton.IsEnabled = false;
        SkipVersionButton.IsEnabled = false;

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            DownloadProgressBar.Value = p.ProgressPercent;
            string receivedMb = FormatMegabytes(p.BytesReceived);
            DownloadProgressText.Text = p.TotalBytes > 0
                ? $"Загрузка: {receivedMb} из {FormatMegabytes(p.TotalBytes)} МБ"
                : $"Загрузка: {receivedMb} МБ";
        });

        try
        {
            UpdateInstallResult result = await _updateService.DownloadAndInstallAsync(
                _update,
                _isRestartMinimizedProvider(),
                progress,
                () => Dispatcher.InvokeAsync(_prepareForExitAsync).Task.Unwrap(),
                _downloadCts.Token);

            if (result.Succeeded)
            {
                _installSucceeded = true;
                Close();
                Application.Current.Shutdown();
                return;
            }

            if (result.BlockReason != UpdateInstallBlockReason.None)
            {
                ApplyBlockedState(result.BlockReason);
            }
            else
            {
                StatusBannerBorder.Visibility = Visibility.Visible;
                StatusBannerText.Text = result.ErrorMessage ?? "Не удалось установить обновление.";
                UpdateNowButton.IsEnabled = true;
                OpenGitHubButton.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _isDownloading = false;
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            LaterButton.IsEnabled = true;
            SkipVersionButton.IsEnabled = true;
        }
    }

    private void CancelDownloadButton_OnClick(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
    }

    private void LaterButton_OnClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void SkipVersionButton_OnClick(object sender, RoutedEventArgs e)
    {
        _updateService.SkipVersion(_update.Version);
        Close();
    }

    private void OpenGitHubButton_OnClick(object sender, RoutedEventArgs e)
    {
        string targetUrl = string.IsNullOrWhiteSpace(_update.ReleasePageUrl)
            ? ServicesUrlFallback
            : _update.ReleasePageUrl;

        Process.Start(new ProcessStartInfo
        {
            FileName = targetUrl,
            UseShellExecute = true
        });
    }

    private const string ServicesUrlFallback = "https://github.com/owl-builds/deskcast/releases/latest";

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isDownloading && !_installSucceeded)
        {
            _downloadCts?.Cancel();
        }

        _downloadCts?.Dispose();
        _downloadCts = null;
        base.OnClosing(e);
    }

    private static string FormatMegabytes(long bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return mb.ToString("0.0", CultureInfo.GetCultureInfo("ru-RU"));
    }
}
