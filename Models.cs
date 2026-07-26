namespace FundQuantDashboard;

public sealed record WatchFund(string Code, string Market, string DisplayName = "");

public sealed record Position(string Code, decimal Units, decimal AverageCost);

public sealed record FundQuote(
    string Code,
    string Market,
    string Name,
    decimal Last,
    decimal PreviousClose,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Change,
    decimal ChangePercent,
    long Volume,
    decimal Amount,
    decimal? NetAssetValue,
    DateTimeOffset MarketTime,
    DateTimeOffset RetrievedAt,
    string SourceName,
    string SourceUrl,
    string SourceKind,
    string Status,
    string? Error = null);

public sealed record HistoryPoint(DateTimeOffset Time, decimal Value);

public sealed record PositionView(
    string Code,
    string Market,
    string Name,
    decimal Units,
    decimal AverageCost,
    decimal Last,
    decimal CostValue,
    decimal MarketValue,
    decimal ProfitLoss,
    decimal ProfitLossPercent,
    decimal DayProfitLoss,
    string QuoteStatus);

public sealed record AlertItem(string Level, string Code, string Title, string Detail);

public sealed record DashboardSummary(
    decimal TotalMarketValue,
    decimal TotalCost,
    decimal TotalProfitLoss,
    decimal TotalProfitLossPercent,
    decimal DayProfitLoss,
    int WatchCount,
    int PositionCount);

public sealed record DashboardResponse(
    DashboardSummary Summary,
    IReadOnlyList<FundQuote> Quotes,
    IReadOnlyList<PositionView> Positions,
    IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>> History,
    IReadOnlyList<AlertItem> Alerts,
    DateTimeOffset GeneratedAt,
    string DataState,
    string Disclaimer);

public sealed record PositionInput(
    string Code,
    decimal Units,
    decimal AverageCost,
    string? Market = null,
    string? DisplayName = null);

public sealed record WatchFundInput(string Code, string Market, string? DisplayName);

public sealed record FundCatalogItem(
    string Code,
    string Market,
    string Name,
    string ProductType,
    string DiscoverySource,
    string DiscoverySourceKind,
    string MarketDataSource);

public sealed record KlinePoint(
    DateOnly Date,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume,
    decimal? Amount);

public sealed record PublicFundHistory(
    string Code,
    string Name,
    IReadOnlyList<KlinePoint> Points,
    string SourceName,
    string SourceUrl,
    DateTimeOffset RetrievedAt);

public sealed record FundDetailResponse(
    FundQuote Quote,
    IReadOnlyList<KlinePoint> Klines,
    string Period,
    string KlineSourceName,
    string KlineSourceUrl,
    string DataStatus,
    DateTimeOffset RetrievedAt,
    string? Error);

public sealed record ResearchFundInput(string Code, string Market, string? Name = null);

public sealed record FundScreenRequest(IReadOnlyList<ResearchFundInput> Candidates);

public sealed record FundResearchMetrics(
    decimal? Return3Month,
    decimal? Return6Month,
    decimal? Return1Year,
    decimal? Return2Year,
    decimal? Return3Year,
    decimal? Return5Year,
    decimal AnnualizedVolatility,
    decimal MaximumDrawdown,
    decimal? SharpeRatio,
    decimal LatestClose,
    decimal? MovingAverage20,
    decimal? MovingAverage60,
    int TradingDays,
    DateOnly StartDate,
    DateOnly EndDate,
    bool HasPotentialCorporateAction,
    string DataQuality);

public sealed record FundScreenItem(
    string Code,
    string Market,
    string Name,
    FundResearchMetrics? Metrics,
    string Result,
    IReadOnlyList<string> Conditions,
    string DataStatus,
    string? Error);

public sealed record FundScreenResponse(
    IReadOnlyList<FundScreenItem> Items,
    string RankScope,
    string DataSource,
    DateTimeOffset RetrievedAt,
    string Disclaimer);

public sealed record BacktestRequest(
    string Code,
    string Market,
    decimal Amount,
    int Years,
    string Frequency,
    string Strategy);

public sealed record BacktestPoint(DateOnly Date, decimal Invested, decimal MarketValue);

public sealed record BacktestResponse(
    string Code,
    string Market,
    string Name,
    string Strategy,
    string Frequency,
    decimal BaseAmount,
    decimal TotalInvested,
    decimal FinalValue,
    decimal ProfitLoss,
    decimal ReturnOnCost,
    decimal UnderlyingMaximumDrawdown,
    int TransactionCount,
    IReadOnlyList<BacktestPoint> Series,
    string DataSource,
    string DataStatus,
    DateTimeOffset RetrievedAt,
    string Disclaimer);

public sealed record ResearchSection(string Title, string Level, string Detail);

public sealed record FundResearchReport(
    FundQuote Quote,
    FundResearchMetrics Metrics,
    IReadOnlyList<ResearchSection> Sections,
    string DataSource,
    string DataStatus,
    DateTimeOffset RetrievedAt,
    string Disclaimer);

public sealed record AssistantRequest(
    string Code,
    string Market,
    string Question,
    string? Provider = "local",
    string? Model = null);

public sealed record LlmProviderInfo(
    string Id,
    string Name,
    bool Configured,
    string DefaultModel,
    IReadOnlyList<string> Models,
    string SetupVariable,
    bool EnvironmentConfigured = false,
    bool SavedKeyConfigured = false);

public sealed record LlmApiKeyInput(string ApiKey);

public sealed record AssistantResponse(
    string Answer,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> SuggestedActions,
    string Mode,
    string Disclaimer);
