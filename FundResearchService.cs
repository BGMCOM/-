using System.Globalization;

namespace FundQuantDashboard;

public sealed class FundResearchService
{
    private const string ResearchDisclaimer = "研究结果基于交易所原始历史成交价，仅用于候选比较和策略复盘，不构成投资建议。";
    private readonly OfficialKlineService klineService;

    public FundResearchService(OfficialKlineService klineService)
    {
        this.klineService = klineService;
    }

    public async Task<FundScreenResponse> ScreenAsync(
        FundScreenRequest request,
        CancellationToken cancellationToken)
    {
        var candidates = request.Candidates
            .Where(item => IsValidFund(item.Code, item.Market))
            .GroupBy(item => $"{item.Market.Trim().ToUpperInvariant()}-{item.Code.Trim()}")
            .Select(group => group.First())
            .Take(12)
            .ToArray();
        if (candidates.Length < 2)
        {
            throw new ArgumentException("候选集至少需要 2 只有效的场内基金。", nameof(request));
        }

        using var concurrency = new SemaphoreSlim(3, 3);
        var tasks = candidates.Select(async candidate =>
        {
            await concurrency.WaitAsync(cancellationToken);
            try
            {
                var market = candidate.Market.Trim().ToUpperInvariant();
                var code = candidate.Code.Trim();
                var detail = await klineService.GetAsync(code, market, "day", 1300, cancellationToken);
                return new ScreenCandidate(
                    code,
                    market,
                    string.IsNullOrWhiteSpace(detail.Quote.Name) ? candidate.Name ?? code : detail.Quote.Name,
                    CalculateMetrics(detail.Klines),
                    detail.DataStatus,
                    null);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or ArgumentException)
            {
                return new ScreenCandidate(
                    candidate.Code.Trim(),
                    candidate.Market.Trim().ToUpperInvariant(),
                    candidate.Name ?? candidate.Code.Trim(),
                    null,
                    "unavailable",
                    exception.Message);
            }
            finally
            {
                concurrency.Release();
            }
        });

        var analyzed = await Task.WhenAll(tasks);
        var available = analyzed.Where(item => item.Metrics is not null && !item.Metrics.HasPotentialCorporateAction).ToArray();
        var items = analyzed.Select(item => BuildScreenItem(item, available)).ToArray();
        return new FundScreenResponse(
            items.OrderBy(item => item.Result == "符合" ? 0 : item.Result == "数据不足" ? 1 : 2)
                .ThenByDescending(item => item.Metrics?.Return1Year)
                .ToArray(),
            "仅在当前候选集内比较，不等同于全市场同类基金排名",
            "上海证券交易所 / 深圳证券交易所历史成交价",
            DateTimeOffset.UtcNow,
            $"4433 为候选集近似筛查；未使用基金公司复权净值、同类分类和经理数据。{ResearchDisclaimer}");
    }

    public async Task<BacktestResponse> BacktestAsync(
        BacktestRequest request,
        CancellationToken cancellationToken)
    {
        ValidateBacktest(request);
        var market = request.Market.Trim().ToUpperInvariant();
        var code = request.Code.Trim();
        var years = Math.Clamp(request.Years, 1, 5);
        var detail = await klineService.GetAsync(code, market, "day", years * 260 + 30, cancellationToken);
        var startDate = DateOnly.FromDateTime(DateTime.Today.AddYears(-years));
        var points = detail.Klines.Where(point => point.Date >= startDate).ToArray();
        if (points.Length < 30)
        {
            throw new ArgumentException("可用历史行情不足 30 个交易日，无法回测。", nameof(request));
        }
        if (FindLastLargePriceGapIndex(points) >= 0)
        {
            throw new ArgumentException("回测区间存在疑似份额折算或除权跳变；交易所原始价格无法还原份额调整，请缩短年限或改用基金公司复权净值。", nameof(request));
        }

        decimal invested = 0;
        decimal units = 0;
        decimal? previousPurchasePrice = null;
        var transactionCount = 0;
        var series = new List<BacktestPoint>(points.Length);
        string? previousPeriod = null;
        for (var index = 0; index < points.Length; index++)
        {
            var point = points[index];
            var periodKey = ResolvePeriodKey(point.Date, request.Frequency);
            if (!string.Equals(periodKey, previousPeriod, StringComparison.Ordinal))
            {
                var contribution = ResolveContribution(
                    request.Amount,
                    request.Strategy,
                    point.Close,
                    previousPurchasePrice,
                    points,
                    index);
                if (point.Close > 0 && contribution > 0)
                {
                    units += contribution / point.Close;
                    invested += contribution;
                    previousPurchasePrice = point.Close;
                    transactionCount++;
                }
                previousPeriod = periodKey;
            }

            series.Add(new BacktestPoint(point.Date, invested, units * point.Close));
        }

        var finalValue = series[^1].MarketValue;
        var profitLoss = finalValue - invested;
        return new BacktestResponse(
            code,
            market,
            string.IsNullOrWhiteSpace(detail.Quote.Name) ? code : detail.Quote.Name,
            NormalizeStrategy(request.Strategy),
            NormalizeFrequency(request.Frequency),
            request.Amount,
            invested,
            finalValue,
            profitLoss,
            invested == 0 ? 0 : profitLoss / invested * 100,
            CalculateMaximumDrawdown(points.Select(point => point.Close)),
            transactionCount,
            Downsample(series, 220),
            detail.KlineSourceName,
            detail.DataStatus,
            detail.RetrievedAt,
            $"按交易日收盘价模拟，允许碎股；未计申购赎回费、交易费、分红和复权影响。{ResearchDisclaimer}");
    }

    public async Task<FundResearchReport> CreateReportAsync(
        string code,
        string market,
        CancellationToken cancellationToken)
    {
        if (!IsValidFund(code, market))
        {
            throw new ArgumentException("基金代码或市场格式不正确。", nameof(code));
        }

        market = market.Trim().ToUpperInvariant();
        code = code.Trim();
        var detail = await klineService.GetAsync(code, market, "day", 1300, cancellationToken);
        var metrics = CalculateMetrics(detail.Klines);
        var sections = BuildReportSections(metrics);
        return new FundResearchReport(
            detail.Quote,
            metrics,
            sections,
            detail.KlineSourceName,
            detail.DataStatus,
            detail.RetrievedAt,
            $"这是基于可验证行情生成的结构化研究摘要，不含新闻情绪、基金经理评价或未验证持仓数据。{ResearchDisclaimer}");
    }

    public async Task<AssistantResponse> AskAsync(
        AssistantRequest request,
        CancellationToken cancellationToken)
    {
        var report = await CreateReportAsync(request.Code, request.Market, cancellationToken);
        var question = request.Question?.Trim() ?? string.Empty;
        if (question.Length == 0)
        {
            throw new ArgumentException("请输入想了解的问题。", nameof(request));
        }

        var metrics = report.Metrics;
        string answer;
        IReadOnlyList<string> actions;
        if (ContainsAny(question, "买", "卖", "推荐", "能不能入", "该不该"))
        {
            answer = "我不能替你做买卖决定，但可以把收益、回撤、波动和定投回测结果摆在一起，帮助你按自己的期限与风险承受能力判断。";
            actions = ["先运行 1/3/5 年定投回测", "比较固定投入与回撤加投", "确认最大回撤是否超出承受范围"];
        }
        else if (ContainsAny(question, "定投", "回测", "怎么投", "策略"))
        {
            answer = "先用相同金额比较固定定投、回撤加投和 200 日均线三种方案，再看收益是否来自承担更大回撤；不要只挑历史收益最高的一条。";
            actions = ["选择与实际计划一致的投入频率", "至少覆盖一个完整涨跌周期", "把费率和分红差异留作额外安全边际"];
        }
        else if (ContainsAny(question, "风险", "回撤", "波动", "亏"))
        {
            answer = $"这段样本的年化波动约 {metrics.AnnualizedVolatility:F2}%，最大回撤约 {metrics.MaximumDrawdown:F2}%。最大回撤比单日涨跌更接近长期持有时可能遇到的压力，但历史值不是未来上限。";
            actions = ["查看最大回撤发生区间", "用可承受亏损反推投入金额", "避免用短期收益覆盖风险判断"];
        }
        else if (ContainsAny(question, "4433", "选基", "对比", "哪只"))
        {
            answer = "4433 必须在同一候选集里做排名，单看一只基金无法判定。请先把想比较的基金加入候选集，再同时检查长期排名、短期排名和数据完整性。";
            actions = ["运行候选集 4433 筛查", "确认候选基金属于可比类别", "再查看回撤与波动而非只看排名"];
        }
        else
        {
            var oneYear = metrics.Return1Year is null ? "数据不足" : $"{metrics.Return1Year:F2}%";
            answer = $"当前可验证样本显示：近一年收益 {oneYear}，年化波动 {metrics.AnnualizedVolatility:F2}%，最大回撤 {metrics.MaximumDrawdown:F2}%。建议继续结合定投回测和候选集排名判断。";
            actions = ["查看结构化分析报告", "运行与你计划一致的定投回测", "加入更多同类候选基金比较"];
        }

        return new AssistantResponse(
            answer,
            BuildEvidence(report),
            actions,
            "本地证据助手（非联网大模型）",
            report.Disclaimer);
    }

    public static FundResearchMetrics CalculateMetrics(IReadOnlyList<KlinePoint> points)
    {
        if (points.Count == 0)
        {
            throw new ArgumentException("没有可计算的历史行情。", nameof(points));
        }

        var lastGapIndex = FindLastLargePriceGapIndex(points);
        var analysisPoints = lastGapIndex >= 0 ? points.Skip(lastGapIndex).ToArray() : points.ToArray();
        var closes = analysisPoints.Select(point => point.Close).ToArray();
        var hasPotentialCorporateAction = lastGapIndex >= 0;
        var dataQuality = hasPotentialCorporateAction
            ? $"检测到单日价格跳变超过 25%，指标仅使用 {analysisPoints[0].Date:yyyy-MM-dd} 之后的数据。"
            : "未检测到超过 25% 的单日价格跳变。";
        return new FundResearchMetrics(
            CalculatePeriodReturn(closes, 63),
            CalculatePeriodReturn(closes, 126),
            CalculatePeriodReturn(closes, 252),
            CalculatePeriodReturn(closes, 504),
            CalculatePeriodReturn(closes, 756),
            CalculatePeriodReturn(closes, 1260),
            CalculateAnnualizedVolatility(closes),
            CalculateMaximumDrawdown(closes),
            CalculateSharpeRatio(closes),
            closes[^1],
            CalculateMovingAverage(closes, 20),
            CalculateMovingAverage(closes, 60),
            analysisPoints.Length,
            analysisPoints[0].Date,
            analysisPoints[^1].Date,
            hasPotentialCorporateAction,
            dataQuality);
    }

    private static FundScreenItem BuildScreenItem(ScreenCandidate candidate, IReadOnlyList<ScreenCandidate> available)
    {
        if (candidate.Metrics is null)
        {
            return new FundScreenItem(
                candidate.Code,
                candidate.Market,
                candidate.Name,
                null,
                "数据不可用",
                [],
                candidate.DataStatus,
                candidate.Error);
        }
        if (candidate.Metrics.HasPotentialCorporateAction)
        {
            return new FundScreenItem(
                candidate.Code,
                candidate.Market,
                candidate.Name,
                candidate.Metrics,
                "数据异常",
                [candidate.Metrics.DataQuality, "已排除候选集长期排名，避免原始价格折算跳变扭曲结果。"],
                candidate.DataStatus,
                candidate.Error);
        }

        var checks = new[]
        {
            BuildRankCheck("近 1 年", candidate, available, item => item.Metrics!.Return1Year, 4),
            BuildRankCheck("近 2 年", candidate, available, item => item.Metrics!.Return2Year, 4),
            BuildRankCheck("近 3 年", candidate, available, item => item.Metrics!.Return3Year, 4),
            BuildRankCheck("近 5 年", candidate, available, item => item.Metrics!.Return5Year, 4),
            BuildRankCheck("近 6 个月", candidate, available, item => item.Metrics!.Return6Month, 3),
            BuildRankCheck("近 3 个月", candidate, available, item => item.Metrics!.Return3Month, 3)
        };
        var result = checks.Any(check => !check.Available)
            ? "数据不足"
            : checks.All(check => check.Passed) ? "符合" : "未符合";
        return new FundScreenItem(
            candidate.Code,
            candidate.Market,
            candidate.Name,
            candidate.Metrics,
            result,
            checks.Select(check => check.Label).ToArray(),
            candidate.DataStatus,
            candidate.Error);
    }

    private static RankCheck BuildRankCheck(
        string label,
        ScreenCandidate candidate,
        IReadOnlyList<ScreenCandidate> available,
        Func<ScreenCandidate, decimal?> selector,
        int denominator)
    {
        var value = selector(candidate);
        var ranked = available.Where(item => selector(item) is not null)
            .OrderByDescending(item => selector(item))
            .ToArray();
        if (value is null || ranked.Length < 2)
        {
            return new RankCheck(false, false, $"{label}：数据不足");
        }

        var rank = Array.FindIndex(ranked, item => item.Code == candidate.Code && item.Market == candidate.Market) + 1;
        var threshold = Math.Max(1, (int)Math.Ceiling(ranked.Length / (decimal)denominator));
        var passed = rank > 0 && rank <= threshold;
        return new RankCheck(true, passed, $"{label}：{value:F2}% · 第 {rank}/{ranked.Length} 名 · {(passed ? "通过" : "未通过")}");
    }

    private static IReadOnlyList<ResearchSection> BuildReportSections(FundResearchMetrics metrics)
    {
        var oneYear = metrics.Return1Year is null ? "样本不足" : $"{metrics.Return1Year:F2}%";
        var trend = metrics.MovingAverage20 is not null && metrics.MovingAverage60 is not null
            ? metrics.LatestClose >= metrics.MovingAverage20 && metrics.MovingAverage20 >= metrics.MovingAverage60
                ? "收盘价位于 20 日与 60 日均线上方，样本趋势偏强。"
                : metrics.LatestClose < metrics.MovingAverage20 && metrics.MovingAverage20 < metrics.MovingAverage60
                    ? "收盘价位于 20 日与 60 日均线下方，样本趋势偏弱。"
                    : "短中期均线信号不一致，样本趋势处于过渡状态。"
            : "均线样本不足。";
        var riskLevel = metrics.MaximumDrawdown <= -25 || metrics.AnnualizedVolatility >= 30 ? "warning" : "normal";
        return
        [
            new ResearchSection("收益样本", "info", $"近一年收益：{oneYear}；覆盖 {metrics.TradingDays} 个交易日（{metrics.StartDate:yyyy-MM-dd} 至 {metrics.EndDate:yyyy-MM-dd}）。"),
            new ResearchSection("风险画像", riskLevel, $"年化波动：{metrics.AnnualizedVolatility:F2}%；最大回撤：{metrics.MaximumDrawdown:F2}%；夏普比率（无风险利率按 0）：{FormatNullable(metrics.SharpeRatio)}。"),
            new ResearchSection("趋势观察", "info", trend),
            new ResearchSection("数据质量", metrics.HasPotentialCorporateAction ? "warning" : "info", metrics.DataQuality),
            new ResearchSection("证据边界", "warning", "交易所成交价不等同于基金公司复权净值；报告未包含经理、持仓披露、新闻舆情和未来预测。")
        ];
    }

    private static IReadOnlyList<string> BuildEvidence(FundResearchReport report) =>
    [
        $"行情来源：{report.DataSource}（{report.DataStatus}）",
        $"样本：{report.Metrics.TradingDays} 个交易日，{report.Metrics.StartDate:yyyy-MM-dd} 至 {report.Metrics.EndDate:yyyy-MM-dd}",
        $"最大回撤：{report.Metrics.MaximumDrawdown:F2}%",
        $"年化波动：{report.Metrics.AnnualizedVolatility:F2}%",
        $"数据质量：{report.Metrics.DataQuality}"
    ];

    private static decimal ResolveContribution(
        decimal baseAmount,
        string strategy,
        decimal close,
        decimal? previousPurchasePrice,
        IReadOnlyList<KlinePoint> points,
        int index)
    {
        return NormalizeStrategy(strategy) switch
        {
            "drawdown" when previousPurchasePrice is not null && close <= previousPurchasePrice * 0.95m => baseAmount * 1.5m,
            "drawdown" when previousPurchasePrice is not null && close >= previousPurchasePrice * 1.05m => baseAmount * 0.5m,
            "ma200" when index >= 199 && close < points.Skip(index - 199).Take(200).Average(point => point.Close) => baseAmount * 2,
            _ => baseAmount
        };
    }

    private static string ResolvePeriodKey(DateOnly date, string frequency) => NormalizeFrequency(frequency) == "weekly"
        ? $"{ISOWeek.GetYear(date.ToDateTime(TimeOnly.MinValue))}-{ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue)):D2}"
        : $"{date.Year}-{date.Month:D2}";

    private static string NormalizeFrequency(string frequency) =>
        frequency.Trim().Equals("weekly", StringComparison.OrdinalIgnoreCase) ? "weekly" : "monthly";

    private static string NormalizeStrategy(string strategy) => strategy.Trim().ToLowerInvariant() switch
    {
        "drawdown" => "drawdown",
        "ma200" => "ma200",
        _ => "fixed"
    };

    private static void ValidateBacktest(BacktestRequest request)
    {
        if (!IsValidFund(request.Code, request.Market))
        {
            throw new ArgumentException("基金代码或市场格式不正确。", nameof(request));
        }
        if (request.Amount is < 10 or > 1_000_000)
        {
            throw new ArgumentException("单次投入金额需在 10 至 1,000,000 元之间。", nameof(request));
        }
        if (request.Years is < 1 or > 5)
        {
            throw new ArgumentException("回测年限仅支持 1 至 5 年。", nameof(request));
        }
    }

    private static bool IsValidFund(string code, string market) =>
        code?.Trim().Length == 6 && code.Trim().All(char.IsDigit) &&
        market?.Trim().ToUpperInvariant() is "SSE" or "SZSE" or "FUND";

    private static decimal? CalculatePeriodReturn(IReadOnlyList<decimal> closes, int tradingDays)
    {
        var startIndex = closes.Count - 1 - tradingDays;
        if (startIndex < 0 || closes[startIndex] <= 0)
        {
            return null;
        }
        return (closes[^1] / closes[startIndex] - 1) * 100;
    }

    private static decimal CalculateAnnualizedVolatility(IReadOnlyList<decimal> closes)
    {
        var returns = closes.TakeLast(Math.Min(253, closes.Count))
            .Zip(closes.TakeLast(Math.Min(253, closes.Count)).Skip(1), (previous, current) => previous == 0 ? 0d : (double)(current / previous - 1))
            .ToArray();
        if (returns.Length < 2)
        {
            return 0;
        }
        var average = returns.Average();
        var variance = returns.Sum(value => Math.Pow(value - average, 2)) / (returns.Length - 1);
        return (decimal)(Math.Sqrt(variance) * Math.Sqrt(252) * 100);
    }

    private static decimal? CalculateSharpeRatio(IReadOnlyList<decimal> closes)
    {
        var window = closes.TakeLast(Math.Min(253, closes.Count)).ToArray();
        var returns = window.Zip(window.Skip(1), (previous, current) => previous == 0 ? 0d : (double)(current / previous - 1)).ToArray();
        if (returns.Length < 2)
        {
            return null;
        }
        var average = returns.Average();
        var variance = returns.Sum(value => Math.Pow(value - average, 2)) / (returns.Length - 1);
        var deviation = Math.Sqrt(variance);
        return deviation == 0 ? null : (decimal)(average / deviation * Math.Sqrt(252));
    }

    private static decimal CalculateMaximumDrawdown(IEnumerable<decimal> values)
    {
        decimal peak = 0;
        decimal maximumDrawdown = 0;
        foreach (var value in values)
        {
            if (value > peak)
            {
                peak = value;
            }
            if (peak > 0)
            {
                maximumDrawdown = Math.Min(maximumDrawdown, (value / peak - 1) * 100);
            }
        }
        return maximumDrawdown;
    }

    private static decimal? CalculateMovingAverage(IReadOnlyList<decimal> closes, int period) =>
        closes.Count < period ? null : closes.TakeLast(period).Average();

    private static int FindLastLargePriceGapIndex(IReadOnlyList<KlinePoint> points)
    {
        var lastGapIndex = -1;
        for (var index = 1; index < points.Count; index++)
        {
            var previous = points[index - 1].Close;
            if (previous <= 0)
            {
                continue;
            }
            var change = Math.Abs(points[index].Close / previous - 1);
            if (change > 0.25m)
            {
                lastGapIndex = index;
            }
        }
        return lastGapIndex;
    }

    private static IReadOnlyList<BacktestPoint> Downsample(IReadOnlyList<BacktestPoint> source, int maximumPoints)
    {
        if (source.Count <= maximumPoints)
        {
            return source;
        }
        var step = (source.Count - 1d) / (maximumPoints - 1d);
        return Enumerable.Range(0, maximumPoints)
            .Select(index => source[(int)Math.Round(index * step)])
            .ToArray();
    }

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string FormatNullable(decimal? value) => value is null ? "数据不足" : value.Value.ToString("F2", CultureInfo.InvariantCulture);

    private sealed record ScreenCandidate(
        string Code,
        string Market,
        string Name,
        FundResearchMetrics? Metrics,
        string DataStatus,
        string? Error);

    private sealed record RankCheck(bool Available, bool Passed, string Label);
}
