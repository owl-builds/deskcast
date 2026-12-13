using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Продакшн-реализация IUiDispatcher поверх WPF Application.Current.Dispatcher.
/// </summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    public bool CheckAccess()
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        return dispatcher is null || dispatcher.CheckAccess();
    }

    public void Invoke(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.Invoke(action);
    }

    public void BeginInvoke(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    public void BeginInvokeRender(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(DispatcherPriority.Render, action);
    }

    public IUiTimer CreateTimer(TimeSpan interval, Action onTick, bool highPriority = false)
    {
        DispatcherPriority priority = highPriority ? DispatcherPriority.Render : DispatcherPriority.Background;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        return new WpfUiTimer(interval, onTick, priority, dispatcher);
    }

    public IUiTimer CreateRenderTicker(Action onTick) => new WpfRenderTicker(onTick);

    private sealed class WpfRenderTicker : IUiTimer
    {
        private readonly Action _onTick;
        private bool _isRunning;
        private bool _disposed;

        public WpfRenderTicker(Action onTick)
        {
            _onTick = onTick;
        }

        public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(16);

        public void Start()
        {
            if (_disposed || _isRunning)
            {
                return;
            }

            _isRunning = true;
            CompositionTarget.Rendering += HandleRendering;
        }

        public void Stop()
        {
            if (!_isRunning)
            {
                return;
            }

            _isRunning = false;
            CompositionTarget.Rendering -= HandleRendering;
        }

        private void HandleRendering(object? sender, EventArgs e)
        {
            if (!_disposed && _isRunning)
            {
                _onTick();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Stop();
        }
    }

    private sealed class WpfUiTimer : IUiTimer
    {
        private readonly DispatcherTimer _timer;
        private readonly Action _onTick;
        private bool _disposed;

        public WpfUiTimer(TimeSpan interval, Action onTick, DispatcherPriority priority, Dispatcher? dispatcher)
        {
            _onTick = onTick;
            _timer = dispatcher is not null
                ? new DispatcherTimer(priority, dispatcher) { Interval = interval }
                : new DispatcherTimer(priority) { Interval = interval };
            _timer.Tick += HandleTick;
        }

        public TimeSpan Interval
        {
            get => _timer.Interval;
            set => _timer.Interval = value;
        }

        public void Start()
        {
            if (!_disposed)
            {
                _timer.Start();
            }
        }

        public void Stop()
        {
            _timer.Stop();
        }

        private void HandleTick(object? sender, EventArgs e)
        {
            if (!_disposed)
            {
                _onTick();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer.Stop();
            _timer.Tick -= HandleTick;
        }
    }
}
