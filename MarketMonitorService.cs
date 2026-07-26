namespace FundQuantDashboard;

public sealed class MarketMonitorService : BackgroundService
{
    private readonly FundRepository repository;
    private readonly OfficialQuoteService quoteService;
    private readonly SemaphoreSlim refreshGate = new(1, 1);

    public MarketMonitorService(FundRepository repository, OfficialQuoteService quoteService)
    {
        this.repository = repository;
        this.quoteService = quoteService;
    }

    public async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        if (!await refreshGate.WaitAsync(0, cancellationToken))
        {
            return;
        }

        try
        {
            var watchlist = await repository.GetWatchlistAsync(cancellationToken);
            var tasks = watchlist.Select(item => FetchWithFallbackAsync(item, cancellationToken));
            var quotes = await Task.WhenAll(tasks);
            await repository.UpdateQuotesAsync(quotes, cancellationToken);
        }
        finally
        {
            refreshGate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RefreshNowAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RefreshNowAsync(stoppingToken);
        }
    }

    private async Task<FundQuote> FetchWithFallbackAsync(WatchFund fund, CancellationToken cancellationToken)
    {
        try
        {
            return await quoteService.FetchAsync(fund, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var cached = await repository.GetCachedQuoteAsync(fund.Code, cancellationToken);
            return cached is null
                ? FundRepository.CreateUnavailableQuote(fund, exception.Message)
                : cached with
                {
                    Status = "stale",
                    RetrievedAt = DateTimeOffset.UtcNow,
                    Error = $"官方接口暂不可用，显示最后成功数据：{exception.Message}"
                };
        }
    }
}
