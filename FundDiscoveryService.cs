using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace FundQuantDashboard;

public sealed class FundDiscoveryService
{
    private static readonly IReadOnlyList<FundCatalogItem> DefaultFunds =
    [
        new("510300", "SSE", "沪深300ETF", "ETF", "上海证券交易所目录", "official", "上海证券交易所"),
        new("159915", "SZSE", "创业板ETF易方达", "ETF", "内置常见指数样例", "reference", "深圳证券交易所"),
        new("510050", "SSE", "上证50ETF", "ETF", "上海证券交易所目录", "official", "上海证券交易所"),
        new("159919", "SZSE", "沪深300ETF嘉实", "ETF", "内置常见指数样例", "reference", "深圳证券交易所"),
        new("512100", "SSE", "中证1000ETF", "ETF", "上海证券交易所目录", "official", "上海证券交易所"),
        new("159928", "SZSE", "消费ETF", "ETF", "内置常见指数样例", "reference", "深圳证券交易所"),
        new("518880", "SSE", "黄金ETF", "ETF", "上海证券交易所目录", "official", "上海证券交易所"),
        new("513100", "SSE", "纳指ETF", "ETF", "上海证券交易所目录", "official", "上海证券交易所")
    ];

    private readonly HttpClient httpClient;
    private readonly PublicFundDataService publicFundData;
    private readonly SemaphoreSlim catalogGate = new(1, 1);
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAt, IReadOnlyList<FundCatalogItem> Items)> searchCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FundCatalogItem> sseCatalog = [];
    private DateTimeOffset catalogExpiresAt;

    public FundDiscoveryService(HttpClient httpClient, PublicFundDataService publicFundData)
    {
        this.httpClient = httpClient;
        this.publicFundData = publicFundData;
        this.httpClient.Timeout = TimeSpan.FromSeconds(12);
        this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("FundQuantDashboard/1.1");
    }

    public async Task<IReadOnlyList<FundCatalogItem>> SearchAsync(string? query, CancellationToken cancellationToken)
    {
        var normalized = query?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            return DefaultFunds;
        }

        if (searchCache.TryGetValue(normalized, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Items;
        }

        IReadOnlyList<FundCatalogItem> officialCatalog;
        try
        {
            officialCatalog = await GetSseCatalogAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            officialCatalog = [];
        }

        var referenceMatches = DefaultFunds
            .Where(item => item.Code.Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                           item.Name.Contains(normalized, StringComparison.OrdinalIgnoreCase));
        var officialMatches = officialCatalog
            .Where(item => item.Code.Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                           item.Name.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(item => item.Name.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(30)
            .ToList();

        var discovered = await SearchPublicIndexAsync(normalized, cancellationToken);
        var combined = referenceMatches
            .Concat(officialMatches)
            .Concat(discovered)
            .GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.DiscoverySourceKind == "official").First())
            .Take(36)
            .ToArray();

        searchCache[normalized] = (DateTimeOffset.UtcNow.AddMinutes(10), combined);
        return combined;
    }

    private async Task<IReadOnlyList<FundCatalogItem>> GetSseCatalogAsync(CancellationToken cancellationToken)
    {
        if (sseCatalog.Count > 0 && catalogExpiresAt > DateTimeOffset.UtcNow)
        {
            return sseCatalog;
        }

        await catalogGate.WaitAsync(cancellationToken);
        try
        {
            if (sseCatalog.Count > 0 && catalogExpiresAt > DateTimeOffset.UtcNow)
            {
                return sseCatalog;
            }

            const string sourceUrl = "https://yunhq.sse.com.cn:32042/v1/sh1/list/exchange/fund?select=code,name,last&begin=0&end=2000";
            using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
            request.Headers.Referrer = new Uri("https://www.sse.com.cn/");
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            sseCatalog = document.RootElement.GetProperty("list")
                .EnumerateArray()
                .Select(item => new FundCatalogItem(
                    item[0].GetString() ?? string.Empty,
                    "SSE",
                    item[1].GetString() ?? string.Empty,
                    ResolveProductType(item[0].GetString()),
                    "上海证券交易所目录",
                    "official",
                    "上海证券交易所"))
                .Where(item => item.Code.Length == 6)
                .ToArray();
            catalogExpiresAt = DateTimeOffset.UtcNow.AddHours(6);
            return sseCatalog;
        }
        finally
        {
            catalogGate.Release();
        }
    }

    private async Task<IReadOnlyList<FundCatalogItem>> SearchPublicIndexAsync(
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            return await publicFundData.SearchAsync(query, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return [];
        }
    }

    private static string ResolveProductType(string? code) => code switch
    {
        not null when code.StartsWith("50", StringComparison.Ordinal) => "LOF / 场内基金",
        not null when code.StartsWith("51", StringComparison.Ordinal) ||
                      code.StartsWith("52", StringComparison.Ordinal) ||
                      code.StartsWith("56", StringComparison.Ordinal) ||
                      code.StartsWith("58", StringComparison.Ordinal) => "ETF",
        _ => "场内基金"
    };
}
