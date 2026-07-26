using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace FundQuantDashboard;

public sealed class OfficialKlineService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly HttpClient httpClient;
    private readonly OfficialQuoteService quoteService;
    private readonly PublicFundDataService publicFundData;
    private readonly FundRepository repository;
    private readonly string cacheDirectory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> cacheGates = new(StringComparer.OrdinalIgnoreCase);

    public OfficialKlineService(
        HttpClient httpClient,
        OfficialQuoteService quoteService,
        PublicFundDataService publicFundData,
        FundRepository repository,
        IHostEnvironment environment)
    {
        this.httpClient = httpClient;
        this.quoteService = quoteService;
        this.publicFundData = publicFundData;
        this.repository = repository;
        this.httpClient.Timeout = TimeSpan.FromSeconds(15);
        this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("FundQuantDashboard/1.1");
        cacheDirectory = Path.Combine(environment.ContentRootPath, "Data", "KlineCache");
        Directory.CreateDirectory(cacheDirectory);
    }

    public async Task<FundDetailResponse> GetAsync(
        string code,
        string market,
        string period,
        int limit,
        CancellationToken cancellationToken)
    {
        code = code.Trim();
        market = market.Trim().ToUpperInvariant();
        period = period.ToLowerInvariant();
        if (period is not ("day" or "week" or "month"))
        {
            throw new ArgumentException("K线周期仅支持 day、week、month。", nameof(period));
        }

        limit = Math.Clamp(limit, 30, 1300);
        var cacheKey = $"{market}-{code}-{period}";
        var cacheGate = cacheGates.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await cacheGate.WaitAsync(cancellationToken);
        try
        {
            CachedKlineRecord? cached;
            try
            {
                cached = await LoadCacheAsync(cacheKey, cancellationToken);
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                cached = null;
            }
            CachedKlineRecord record;
            string dataStatus;
            string? error = null;

            try
            {
                record = market switch
                {
                    "SSE" => await FetchSseAsync(code, period, limit, cancellationToken),
                    "SZSE" => await FetchSzseAsync(code, period, limit, cancellationToken),
                    "FUND" => await FetchPublicFundAsync(code, period, limit, cancellationToken),
                    _ => throw new ArgumentException("市场仅支持 SSE 或 SZSE。", nameof(market))
                };
                await SaveCacheAsync(cacheKey, record, cancellationToken);
                dataStatus = market == "FUND" ? "public" : "official";
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
            {
                if (cached is null)
                {
                    throw new HttpRequestException($"官方K线暂不可用且没有本地缓存：{exception.Message}", exception);
                }

                record = cached;
                dataStatus = "stale";
                error = $"官方K线接口暂不可用，显示最后成功缓存：{exception.Message}";
            }

            FundQuote quote;
            try
            {
                quote = await quoteService.FetchAsync(new WatchFund(code, market, record.Name ?? string.Empty), cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
            {
                quote = await repository.GetCachedQuoteAsync(code, cancellationToken) ??
                        BuildQuoteFromRecord(code, market, record, exception.Message);
            }

            return new FundDetailResponse(
                quote,
                record.Points.TakeLast(limit).ToArray(),
                period,
                record.SourceName,
                record.SourceUrl,
                dataStatus,
                record.RetrievedAt,
                error);
        }
        finally
        {
            cacheGate.Release();
        }
    }

    private async Task<CachedKlineRecord> FetchSseAsync(
        string code,
        string period,
        int limit,
        CancellationToken cancellationToken)
    {
        var sourceUrl = $"https://yunhq.sse.com.cn:32042/v1/sh1/dayk/{code}?begin=-{limit}&end=-1&period={period}&select=date,open,high,low,close,volume";
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Referrer = new Uri("https://www.sse.com.cn/");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var points = document.RootElement.GetProperty("kline")
            .EnumerateArray()
            .Select(item => new KlinePoint(
                ParseSseDate(item[0].GetInt32()),
                ReadDecimal(item[1]),
                ReadDecimal(item[2]),
                ReadDecimal(item[3]),
                ReadDecimal(item[4]),
                item[5].GetInt64(),
                null))
            .ToArray();

        if (points.Length == 0)
        {
            throw new HttpRequestException("上交所返回了空K线数据。代码可能不是有效场内基金。 ");
        }

        return new CachedKlineRecord(points, "上海证券交易所", sourceUrl, DateTimeOffset.UtcNow);
    }

    private async Task<CachedKlineRecord> FetchSzseAsync(
        string code,
        string period,
        int limit,
        CancellationToken cancellationToken)
    {
        var cycleType = period switch
        {
            "day" => 32,
            "week" => 33,
            "month" => 34,
            _ => 32
        };
        var sourceUrl = $"https://www.szse.cn/api/market/ssjjhq/getHistoryData?marketId=1&code={code}&cycleType={cycleType}";
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Referrer = new Uri("https://www.szse.cn/");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var data = document.RootElement.GetProperty("data").GetProperty("picupdata");
        var points = data.EnumerateArray()
            .Select(item => new KlinePoint(
                DateOnly.ParseExact(item[0].GetString() ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                ReadDecimal(item[1]),
                ReadDecimal(item[4]),
                ReadDecimal(item[3]),
                ReadDecimal(item[2]),
                item[7].GetInt64(),
                item.GetArrayLength() > 8 ? ReadDecimal(item[8]) : null))
            .TakeLast(limit)
            .ToArray();

        if (points.Length == 0)
        {
            throw new HttpRequestException("深交所返回了空K线数据。代码可能不是有效场内基金。 ");
        }

        return new CachedKlineRecord(points, "深圳证券交易所", sourceUrl, DateTimeOffset.UtcNow);
    }

    private async Task<CachedKlineRecord> FetchPublicFundAsync(
        string code,
        string period,
        int limit,
        CancellationToken cancellationToken)
    {
        var history = await publicFundData.GetHistoryAsync(code, cancellationToken);
        var points = ResamplePublicFundPoints(history.Points, period)
            .TakeLast(limit)
            .ToArray();
        if (points.Length == 0)
        {
            throw new HttpRequestException("天天基金未返回可用的历史单位净值数据。");
        }

        return new CachedKlineRecord(
            points,
            history.SourceName,
            history.SourceUrl,
            history.RetrievedAt,
            history.Name);
    }

    private static IReadOnlyList<KlinePoint> ResamplePublicFundPoints(
        IReadOnlyList<KlinePoint> points,
        string period)
    {
        if (period == "day")
        {
            return points;
        }

        return points
            .GroupBy(point => period == "week"
                ? $"{ISOWeek.GetYear(point.Date.ToDateTime(TimeOnly.MinValue))}-{ISOWeek.GetWeekOfYear(point.Date.ToDateTime(TimeOnly.MinValue))}"
                : $"{point.Date.Year:D4}-{point.Date.Month:D2}")
            .Select(group =>
            {
                var ordered = group.OrderBy(point => point.Date).ToArray();
                return new KlinePoint(
                    ordered[^1].Date,
                    ordered[0].Open,
                    ordered.Max(point => point.High),
                    ordered.Min(point => point.Low),
                    ordered[^1].Close,
                    0,
                    null);
            })
            .OrderBy(point => point.Date)
            .ToArray();
    }

    private static FundQuote BuildQuoteFromRecord(
        string code,
        string market,
        CachedKlineRecord record,
        string error)
    {
        var latest = record.Points[^1];
        var previous = record.Points.Count > 1 ? record.Points[^2] : latest;
        var change = latest.Close - previous.Close;
        return new FundQuote(
            code,
            market,
            record.Name ?? code,
            latest.Close,
            previous.Close,
            latest.Open,
            latest.High,
            latest.Low,
            change,
            previous.Close == 0 ? 0 : change / previous.Close * 100,
            0,
            0,
            market == "FUND" ? latest.Close : null,
            new DateTimeOffset(latest.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8)),
            DateTimeOffset.UtcNow,
            record.SourceName,
            record.SourceUrl,
            market == "FUND" ? "public" : "official",
            "stale",
            error);
    }

    private async Task<CachedKlineRecord?> LoadCacheAsync(string cacheKey, CancellationToken cancellationToken)
    {
        var path = Path.Combine(cacheDirectory, cacheKey + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<CachedKlineRecord>(stream, JsonOptions, cancellationToken);
    }

    private async Task SaveCacheAsync(
        string cacheKey,
        CachedKlineRecord record,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(cacheDirectory, cacheKey + ".json");
        var temporaryPath = path + ".tmp";
        await using (var stream = File.Create(temporaryPath))
        {
            await JsonSerializer.SerializeAsync(stream, record, JsonOptions, cancellationToken);
        }

        File.Move(temporaryPath, path, true);
    }

    private static DateOnly ParseSseDate(int value) =>
        DateOnly.ParseExact(value.ToString("D8", CultureInfo.InvariantCulture), "yyyyMMdd", CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var numericValue))
        {
            return numericValue;
        }

        return decimal.TryParse(element.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var textValue)
            ? textValue
            : 0;
    }

    private sealed record CachedKlineRecord(
        IReadOnlyList<KlinePoint> Points,
        string SourceName,
        string SourceUrl,
        DateTimeOffset RetrievedAt,
        string? Name = null);
}
