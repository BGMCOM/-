using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace FundQuantDashboard;

public sealed class PublicFundDataService
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    private readonly HttpClient httpClient;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAt, PublicFundHistory History)> historyCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> historyGates = new(StringComparer.OrdinalIgnoreCase);

    public PublicFundDataService(HttpClient httpClient)
    {
        this.httpClient = httpClient;
        this.httpClient.Timeout = TimeSpan.FromSeconds(25);
        this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("FundQuantDashboard/1.2");
    }

    public async Task<IReadOnlyList<FundCatalogItem>> SearchAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var sourceUrl = $"https://fundsuggest.eastmoney.com/FundSearch/api/FundSearchAPI.ashx?m=1&key={Uri.EscapeDataString(query)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Referrer = new Uri("https://fund.eastmoney.com/");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("Datas", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<FundCatalogItem>();
        foreach (var item in data.EnumerateArray())
        {
            var code = ReadString(item, "CODE");
            if (code.Length != 6 || !code.All(char.IsDigit) ||
                !item.TryGetProperty("FundBaseInfo", out var baseInfo) ||
                baseInfo.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var category = ReadString(item, "CATEGORYDESC");
            if (category.Length > 0 && !category.Contains("基金", StringComparison.Ordinal))
            {
                continue;
            }

            var name = ReadString(item, "NAME");
            var productType = ReadString(baseInfo, "FTYPE");
            results.Add(new FundCatalogItem(
                code,
                "FUND",
                name.Length == 0 ? code : name,
                productType.Length == 0 ? "场外公募基金" : productType,
                "天天基金公开基金索引",
                "public",
                "天天基金公开净值"));
        }

        return results
            .GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(50)
            .ToArray();
    }

    public async Task<PublicFundHistory> GetHistoryAsync(
        string code,
        CancellationToken cancellationToken)
    {
        if (historyCache.TryGetValue(code, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.History;
        }

        var cacheGate = historyGates.GetOrAdd(code, _ => new SemaphoreSlim(1, 1));
        await cacheGate.WaitAsync(cancellationToken);
        try
        {
            if (historyCache.TryGetValue(code, out cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            {
                return cached.History;
            }

            var sourceUrl = $"https://fund.eastmoney.com/pingzhongdata/{code}.js";
            using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
            request.Headers.Referrer = new Uri($"https://fund.eastmoney.com/{code}.html");
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var script = await response.Content.ReadAsStringAsync(cancellationToken);
            var name = ExtractScriptString(script, "fS_name");
            var trendJson = ExtractScriptArray(script, "Data_netWorthTrend");

            using var trendDocument = JsonDocument.Parse(trendJson);
            var points = trendDocument.RootElement
                .EnumerateArray()
                .Select(item =>
                {
                    var timestamp = item.TryGetProperty("x", out var timestampElement) && timestampElement.TryGetInt64(out var value)
                        ? value
                        : 0;
                    var netAssetValue = item.TryGetProperty("y", out var netAssetValueElement)
                        ? ReadDecimal(netAssetValueElement)
                        : 0;
                    var date = timestamp > 0
                        ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(timestamp).UtcDateTime)
                        : default;
                    return new KlinePoint(date, netAssetValue, netAssetValue, netAssetValue, netAssetValue, 0, null);
                })
                .Where(point => point.Date != default && point.Close > 0)
                .OrderBy(point => point.Date)
                .ToArray();

            if (points.Length < 2)
            {
                throw new HttpRequestException("天天基金未返回可用的历史单位净值数据。");
            }

            var history = new PublicFundHistory(
                code,
                name.Length == 0 ? code : name,
                points,
                "天天基金公开净值",
                $"https://fund.eastmoney.com/{code}.html",
                DateTimeOffset.UtcNow);
            historyCache[code] = (DateTimeOffset.UtcNow.AddMinutes(30), history);
            return history;
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException("天天基金历史净值数据格式暂时不可用。", exception);
        }
        finally
        {
            cacheGate.Release();
        }
    }

    public async Task<FundQuote> GetQuoteAsync(
        WatchFund fund,
        CancellationToken cancellationToken)
    {
        var history = await GetHistoryAsync(fund.Code, cancellationToken);
        var latest = history.Points[^1];
        var previous = history.Points[^2];
        var change = latest.Close - previous.Close;
        return new FundQuote(
            fund.Code,
            "FUND",
            string.IsNullOrWhiteSpace(history.Name) ? fund.DisplayName : history.Name,
            latest.Close,
            previous.Close,
            latest.Close,
            latest.Close,
            latest.Close,
            change,
            previous.Close == 0 ? 0 : change / previous.Close * 100,
            0,
            0,
            latest.Close,
            new DateTimeOffset(latest.Date.ToDateTime(TimeOnly.MinValue), BeijingOffset),
            history.RetrievedAt,
            history.SourceName,
            history.SourceUrl,
            "public",
            "closed",
            null);
    }

    private static string ExtractScriptString(string script, string variableName)
    {
        var marker = $"var {variableName} = ";
        var markerIndex = script.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return string.Empty;
        }

        var valueStart = markerIndex + marker.Length;
        var valueEnd = script.IndexOf(';', valueStart);
        if (valueEnd < 0)
        {
            return string.Empty;
        }

        var json = script[valueStart..valueEnd].Trim();
        try
        {
            return JsonSerializer.Deserialize<string>(json) ?? string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string ExtractScriptArray(string script, string variableName)
    {
        var marker = $"var {variableName} = ";
        var markerIndex = script.IndexOf(marker, StringComparison.Ordinal);
        var arrayStart = markerIndex < 0 ? -1 : script.IndexOf('[', markerIndex + marker.Length);
        var arrayEnd = arrayStart < 0 ? -1 : script.IndexOf("];", arrayStart, StringComparison.Ordinal);
        if (arrayStart < 0 || arrayEnd < arrayStart)
        {
            throw new HttpRequestException("天天基金未返回历史单位净值曲线。");
        }

        return script[arrayStart..(arrayEnd + 1)];
    }

    private static string ReadString(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var value))
        {
            return string.Empty;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty
        };
    }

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
}
