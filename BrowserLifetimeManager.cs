namespace FundQuantDashboard;

public sealed class BrowserLifetimeManager(
    IHostApplicationLifetime applicationLifetime,
    bool enabled)
{
    private readonly object _connectionLock = new();
    private int _connectionCount;
    private CancellationTokenSource? _pendingShutdown;

    public IDisposable Connect()
    {
        if (!enabled)
        {
            return DisabledBrowserConnection.Instance;
        }

        lock (_connectionLock)
        {
            _connectionCount++;
            _pendingShutdown?.Cancel();
            _pendingShutdown = null;
        }

        return new BrowserConnection(this);
    }

    private void Disconnect()
    {
        CancellationTokenSource? shutdown = null;
        lock (_connectionLock)
        {
            if (_connectionCount > 0)
            {
                _connectionCount--;
            }

            if (_connectionCount == 0 && !applicationLifetime.ApplicationStopping.IsCancellationRequested)
            {
                shutdown = CancellationTokenSource.CreateLinkedTokenSource(applicationLifetime.ApplicationStopping);
                _pendingShutdown = shutdown;
            }
        }

        if (shutdown is not null)
        {
            _ = StopAfterGracePeriodAsync(shutdown);
        }
    }

    private async Task StopAfterGracePeriodAsync(CancellationTokenSource shutdown)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), shutdown.Token);

            lock (_connectionLock)
            {
                if (!ReferenceEquals(_pendingShutdown, shutdown) || _connectionCount != 0)
                {
                    return;
                }

                _pendingShutdown = null;
            }

            applicationLifetime.StopApplication();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            shutdown.Dispose();
        }
    }

    private sealed class BrowserConnection(BrowserLifetimeManager owner) : IDisposable
    {
        private BrowserLifetimeManager? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.Disconnect();
        }
    }

    private sealed class DisabledBrowserConnection : IDisposable
    {
        public static DisabledBrowserConnection Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
