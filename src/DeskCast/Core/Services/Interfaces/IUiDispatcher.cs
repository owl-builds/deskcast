namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Управляемый таймер UI-потока (обёртка над DispatcherTimer для тестируемости).
/// </summary>
public interface IUiTimer : IDisposable
{
    TimeSpan Interval { get; set; }
    void Start();
    void Stop();
}

/// <summary>
/// Абстракция диспетчера UI-потока для сервисов, работающих с WPF-оверлеями и системными событиями.
/// </summary>
public interface IUiDispatcher
{
    bool CheckAccess();
    void Invoke(Action action);
    void BeginInvoke(Action action);
    void BeginInvokeRender(Action action);
    IUiTimer CreateTimer(TimeSpan interval, Action onTick, bool highPriority = false);
    IUiTimer CreateRenderTicker(Action onTick);
}
