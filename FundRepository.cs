using System.Text.Json;

namespace FundQuantDashboard;

public sealed class FundRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string dataDirectory;
    private readonly SemaphoreSlim gate = new(1, 1);
    private List<WatchFund> watchlist = [];
    private List<Position> positions = [];
    private Dictionary<string, FundQuote> quotes = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<HistoryPoint>> history = new(StringComparer.OrdinalIgnoreCase);

    public FundRepository(IHostEnvironment environment)
    {
        dataDirectory = Path.Combine(environment.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            watchlist = await LoadAsync(
                "watchlist.json",
                new List<WatchFund>
                {
                    new("510300", "SSE", "沪深300ETF"),
                    new("159915", "SZSE", "创业板ETF")
                },
                cancellationToken);
            positions = await LoadAsync("positions.json", new List<Position>(), cancellationToken);
            quotes = await LoadAsync(
                "quote-cache.json",
                new Dictionary<string, FundQuote>(StringComparer.OrdinalIgnoreCase),
                cancellationToken);
            history = await LoadAsync(
                "history.json",
                new Dictionary<string, List<HistoryPoint>>(StringComparer.OrdinalIgnoreCase),
                cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<WatchFund>> GetWatchlistAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            return watchlist.ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<FundQuote?> GetCachedQuoteAsync(string code, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            return quotes.GetValueOrDefault(code);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task UpdateQuotesAsync(IEnumerable<FundQuote> updates, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var quote in updates)
            {
                quotes[quote.Code] = quote;
                if (quote.Status == "unavailable" || quote.Last <= 0)
                {
                    continue;
                }

                if (!history.TryGetValue(quote.Code, out var points))
                {
                    points = [];
                    history[quote.Code] = points;
                }

                if (points.Count == 0 || points[^1].Time != quote.MarketTime || points[^1].Value != quote.Last)
                {
                    points.Add(new HistoryPoint(quote.MarketTime, quote.Last));
                    if (points.Count > 600)
                    {
                        points.RemoveRange(0, points.Count - 600);
                    }
                }
            }

            await SaveAsync("quote-cache.json", quotes, cancellationToken);
            await SaveAsync("history.json", history, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task AddWatchFundAsync(WatchFund fund, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var existingIndex = watchlist.FindIndex(item => item.Code.Equals(fund.Code, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                watchlist[existingIndex] = fund;
            }
            else
            {
                watchlist.Add(fund);
            }

            await SaveAsync("watchlist.json", watchlist, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task RemoveWatchFundAsync(string code, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            watchlist.RemoveAll(item => item.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            await SaveAsync("watchlist.json", watchlist, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task UpsertPositionAsync(Position position, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var existingIndex = positions.FindIndex(item => item.Code.Equals(position.Code, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                positions[existingIndex] = position;
            }
            else
            {
                positions.Add(position);
            }

            await SaveAsync("positions.json", positions, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task RemovePositionAsync(string code, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            positions.RemoveAll(item => item.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            await SaveAsync("positions.json", positions, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<DashboardResponse> CreateDashboardAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var quoteList = watchlist
                .Select(item => quotes.GetValueOrDefault(item.Code) ?? CreateUnavailableQuote(item, "尚未取得官方行情"))
                .ToArray();

            var positionViews = positions.Select(position =>
            {
                var quote = quotes.GetValueOrDefault(position.Code);
                var watchedFund = watchlist.FirstOrDefault(item => item.Code.Equals(position.Code, StringComparison.OrdinalIgnoreCase));
                var last = quote?.Last ?? 0;
                var previousClose = quote?.PreviousClose ?? last;
                var costValue = position.Units * position.AverageCost;
                var marketValue = position.Units * last;
                var profitLoss = marketValue - costValue;
                var profitLossPercent = costValue == 0 ? 0 : profitLoss / costValue * 100;
                var dayProfitLoss = position.Units * (last - previousClose);

                return new PositionView(
                    position.Code,
                    quote?.Market ?? watchedFund?.Market ?? string.Empty,
                    quote?.Name ?? watchedFund?.DisplayName ?? position.Code,
                    position.Units,
                    position.AverageCost,
                    last,
                    costValue,
                    marketValue,
                    profitLoss,
                    profitLossPercent,
                    dayProfitLoss,
                    quote?.Status ?? "unavailable");
            }).ToArray();

            var totalMarketValue = positionViews.Sum(item => item.MarketValue);
            var totalCost = positionViews.Sum(item => item.CostValue);
            var totalProfitLoss = totalMarketValue - totalCost;
            var summary = new DashboardSummary(
                totalMarketValue,
                totalCost,
                totalProfitLoss,
                totalCost == 0 ? 0 : totalProfitLoss / totalCost * 100,
                positionViews.Sum(item => item.DayProfitLoss),
                quoteList.Length,
                positionViews.Length);

            var alerts = BuildAlerts(quoteList, positionViews);
            var historyView = history.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<HistoryPoint>)pair.Value.ToArray(),
                StringComparer.OrdinalIgnoreCase);
            var dataState = quoteList.Any(item => item.Status == "unavailable")
                ? "partial"
                : quoteList.Any(item => item.Status == "stale")
                    ? "stale"
                    : quoteList.All(item => item.Status == "closed")
                        ? "closed"
                        : "live";

            return new DashboardResponse(
                summary,
                quoteList,
                positionViews,
                historyView,
                alerts,
                DateTimeOffset.UtcNow,
                dataState,
                "本工具仅用于行情观察、持仓记录与模拟研究，不构成投资建议，也不会自动执行真实交易。投资有风险，决策需由用户本人确认。");
        }
        finally
        {
            gate.Release();
        }
    }

    public static FundQuote CreateUnavailableQuote(WatchFund fund, string error) => new(
        fund.Code,
        fund.Market,
        string.IsNullOrWhiteSpace(fund.DisplayName) ? fund.Code : fund.DisplayName,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        null,
        DateTimeOffset.MinValue,
        DateTimeOffset.UtcNow,
        fund.Market == "SSE" ? "上海证券交易所" : fund.Market == "SZSE" ? "深圳证券交易所" : "天天基金公开净值",
        string.Empty,
        "official",
        "unavailable",
        error);

    private static IReadOnlyList<AlertItem> BuildAlerts(
        IReadOnlyList<FundQuote> quoteList,
        IReadOnlyList<PositionView> positionViews)
    {
        var alerts = new List<AlertItem>();

        foreach (var quote in quoteList)
        {
            if (quote.Status is "stale" or "unavailable")
            {
                alerts.Add(new AlertItem("data", quote.Code, "行情数据需要确认", quote.Error ?? "官方数据暂不可用"));
            }
            else if (Math.Abs(quote.ChangePercent) >= 2)
            {
                alerts.Add(new AlertItem(
                    "volatility",
                    quote.Code,
                    "日内波动较大",
                    $"{quote.Name} 较昨收变动 {quote.ChangePercent:+0.00;-0.00;0.00}%"));
            }
        }

        foreach (var position in positionViews.Where(item => Math.Abs(item.ProfitLossPercent) >= 10))
        {
            alerts.Add(new AlertItem(
                "position",
                position.Code,
                "持仓偏离成本较大",
                $"当前相对成本变动 {position.ProfitLossPercent:+0.00;-0.00;0.00}%，请结合自己的风险计划复核。"));
        }

        if (alerts.Count == 0)
        {
            alerts.Add(new AlertItem("normal", "ALL", "当前没有异常提醒", "数据源状态正常，未触发预设波动阈值。"));
        }

        return alerts;
    }

    private async Task<T> LoadAsync<T>(string fileName, T fallback, CancellationToken cancellationToken)
    {
        var path = Path.Combine(dataDirectory, fileName);
        if (!File.Exists(path))
        {
            await SaveAsync(fileName, fallback, cancellationToken);
            return fallback;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken) ?? fallback;
    }

    private async Task SaveAsync<T>(string fileName, T value, CancellationToken cancellationToken)
    {
        var path = Path.Combine(dataDirectory, fileName);
        var temporaryPath = path + ".tmp";
        await using (var stream = File.Create(temporaryPath))
        {
            await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken);
        }

        File.Move(temporaryPath, path, true);
    }
}
