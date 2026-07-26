using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace FundQuantDashboard;

public sealed class OfficialQuoteService
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    private readonly HttpClient httpClient;
    private readonly PublicFundDataService publicFundData;

    public OfficialQuoteService(HttpClient httpClient, PublicFundDataService publicFundData)
    {
        this.httpClient = httpClient;
        this.publicFundData = publicFundData;
        this.httpClient.Timeout = TimeSpan.FromSeconds(12);
        this.httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FundQuantDashboard", "1.0"));
    }

    public async Task<FundQuote> FetchAsync(WatchFund fund, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return fund.Market.ToUpperInvariant() switch
                {
                    "SSE" => await FetchSseAsync(fund, cancellationToken),
                    "SZSE" => await FetchSzseAsync(fund, cancellationToken),
                    "FUND" => await publicFundData.GetQuoteAsync(fund, cancellationToken),
                    _ => throw new InvalidOperationException($"不支持的市场：{fund.Market}")
                };
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
            {
                lastError = exception;
                if (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), cancellationToken);
                }
            }
        }

        throw new HttpRequestException($"连续三次读取官方行情失败：{lastError?.Message}", lastError);
    }

    private async Task<FundQuote> FetchSseAsync(WatchFund fund, CancellationToken cancellationToken)
    {
        var sourceUrl = $"https://yunhq.sse.com.cn:32042/v1/sh1/snap/{fund.Code}?select=name,last,open,high,low,prev_close,volume,amount,tradephase";
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Referrer = new Uri("https://www.sse.com.cn/");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var snap = root.GetProperty("snap");
        var last = ReadDecimal(snap[1]);
        var previousClose = ReadDecimal(snap[5]);
        var marketTime = ParseSseTime(root.GetProperty("date").GetInt32(), root.GetProperty("time").GetInt32());

        return new FundQuote(
            fund.Code,
            "SSE",
            snap[0].GetString() ?? fund.DisplayName,
            last,
            previousClose,
            ReadDecimal(snap[2]),
            ReadDecimal(snap[3]),
            ReadDecimal(snap[4]),
            last - previousClose,
            previousClose == 0 ? 0 : (last - previousClose) / previousClose * 100,
            snap[6].GetInt64(),
            ReadDecimal(snap[7]),
            null,
            marketTime,
            DateTimeOffset.UtcNow,
            "上海证券交易所",
            sourceUrl,
            "official",
            ResolveMarketStatus(marketTime),
            null);
    }

    private async Task<FundQuote> FetchSzseAsync(WatchFund fund, CancellationToken cancellationToken)
    {
        var sourceUrl = $"https://www.szse.cn/api/market/ssjjhq/getTimeData?marketId=1&code={fund.Code}";
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Referrer = new Uri("https://www.szse.cn/");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var data = document.RootElement.GetProperty("data");
        var last = ReadDecimal(data.GetProperty("now"));
        var previousClose = ReadDecimal(data.GetProperty("close"));
        var marketTime = ParseBeijingTime(data.GetProperty("marketTime").GetString());

        return new FundQuote(
            fund.Code,
            "SZSE",
            data.GetProperty("name").GetString() ?? fund.DisplayName,
            last,
            previousClose,
            ReadDecimal(data.GetProperty("open")),
            ReadDecimal(data.GetProperty("high")),
            ReadDecimal(data.GetProperty("low")),
            last - previousClose,
            previousClose == 0 ? 0 : (last - previousClose) / previousClose * 100,
            data.GetProperty("volume").GetInt64(),
            ReadDecimal(data.GetProperty("amount")),
            data.TryGetProperty("netValue", out var netValue) ? ReadDecimal(netValue) : null,
            marketTime,
            DateTimeOffset.UtcNow,
            "深圳证券交易所",
            sourceUrl,
            "official",
            ResolveMarketStatus(marketTime),
            null);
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

    private static DateTimeOffset ParseSseTime(int date, int time)
    {
        var value = $"{date:D8}{time:D6}";
        var parsed = DateTime.ParseExact(value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None);
        return new DateTimeOffset(parsed, BeijingOffset);
    }

    private static DateTimeOffset ParseBeijingTime(string? value)
    {
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return new DateTimeOffset(parsed, BeijingOffset);
        }

        return DateTimeOffset.UtcNow.ToOffset(BeijingOffset);
    }

    private static string ResolveMarketStatus(DateTimeOffset marketTime)
    {
        var now = DateTimeOffset.UtcNow.ToOffset(BeijingOffset);
        var weekday = now.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;
        var currentTime = now.TimeOfDay;
        var trading = weekday &&
            ((currentTime >= new TimeSpan(9, 25, 0) && currentTime <= new TimeSpan(11, 35, 0)) ||
             (currentTime >= new TimeSpan(12, 55, 0) && currentTime <= new TimeSpan(15, 5, 0)));
        return trading && now - marketTime < TimeSpan.FromMinutes(5) ? "live" : "closed";
    }
}
