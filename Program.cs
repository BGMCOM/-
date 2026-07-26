using System.Diagnostics;
using System.Text.RegularExpressions;
using FundQuantDashboard;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
var port = 5188;
for (var argumentIndex = 0; argumentIndex < args.Length - 1; argumentIndex++)
{
    if (args[argumentIndex].Equals("--port", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(args[argumentIndex + 1], out var requestedPort) &&
        requestedPort is >= 1024 and <= 65535)
    {
        port = requestedPort;
        break;
    }
}

var localUrl = $"http://127.0.0.1:{port}";
var browserLifecycleEnabled = !args.Contains("--no-browser", StringComparer.OrdinalIgnoreCase);
var browserWindowEnabled = browserLifecycleEnabled &&
    !args.Contains("--no-browser-window", StringComparer.OrdinalIgnoreCase);
builder.WebHost.UseUrls(localUrl);
var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "Data");
var protectionKeyDirectory = Path.Combine(dataDirectory, "ProtectionKeys");
Directory.CreateDirectory(protectionKeyDirectory);
var dataProtection = builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(protectionKeyDirectory))
    .SetApplicationName("FundQuantDashboard");
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi();
}
builder.Services.AddSingleton<FundRepository>();
builder.Services.AddSingleton<LlmSecretStore>();
builder.Services.AddHttpClient<OfficialQuoteService>();
builder.Services.AddHttpClient<FundDiscoveryService>();
builder.Services.AddHttpClient<OfficialKlineService>();
builder.Services.AddHttpClient<PublicFundDataService>();
builder.Services.AddHttpClient<LlmGateway>();
builder.Services.AddTransient<FundResearchService>();
builder.Services.AddSingleton<MarketMonitorService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<MarketMonitorService>());
builder.Services.AddSingleton(provider => new BrowserLifetimeManager(
    provider.GetRequiredService<IHostApplicationLifetime>(),
    browserLifecycleEnabled));

var app = builder.Build();
var repository = app.Services.GetRequiredService<FundRepository>();
await repository.InitializeAsync();

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    app.Logger.LogError(exception, "Unhandled request failure for {Path}", context.Request.Path);
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { error = "请求处理失败，服务已记录错误，请稍后重试。" });
}));

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

app.MapGet("/api/lifecycle", async (HttpContext context, BrowserLifetimeManager browserLifetime) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    using var connection = browserLifetime.Connect();
    var buffer = new byte[256];

    try
    {
        while (socket.State is System.Net.WebSockets.WebSocketState.Open or
               System.Net.WebSockets.WebSocketState.CloseReceived)
        {
            var result = await socket.ReceiveAsync(buffer, context.RequestAborted);
            if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
            {
                break;
            }
        }
    }
    catch (OperationCanceledException)
    {
    }
    catch (System.Net.WebSockets.WebSocketException)
    {
    }
});

app.MapGet("/api/dashboard", async (FundRepository data, CancellationToken cancellationToken) =>
    Results.Ok(await data.CreateDashboardAsync(cancellationToken)));

app.MapGet("/api/funds/search", async (
    string? q,
    FundDiscoveryService discovery,
    CancellationToken cancellationToken) =>
    Results.Ok(await discovery.SearchAsync(q, cancellationToken)));

app.MapGet("/api/funds/{market}/{code}", async (
    string market,
    string code,
    string? period,
    int? limit,
    OfficialKlineService klines,
    CancellationToken cancellationToken) =>
{
    market = market.Trim().ToUpperInvariant();
    code = code.Trim();
    if (!Regex.IsMatch(code, "^[0-9]{6}$") || market is not ("SSE" or "SZSE" or "FUND"))
    {
        return Results.BadRequest(new { error = "基金代码或市场格式不正确。" });
    }

    try
    {
        return Results.Ok(await klines.GetAsync(code, market, period ?? "day", limit ?? 120, cancellationToken));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (HttpRequestException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapPost("/api/research/screen", async (
    FundScreenRequest request,
    FundResearchService research,
    CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await research.ScreenAsync(request, cancellationToken));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (HttpRequestException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapPost("/api/research/backtest", async (
    BacktestRequest request,
    FundResearchService research,
    CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await research.BacktestAsync(request, cancellationToken));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (HttpRequestException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapGet("/api/research/{market}/{code}", async (
    string market,
    string code,
    FundResearchService research,
    CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await research.CreateReportAsync(code, market, cancellationToken));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (HttpRequestException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapGet("/api/assistant/providers", async (
    LlmGateway gateway,
    CancellationToken cancellationToken) =>
    Results.Ok(await gateway.GetProvidersAsync(cancellationToken)));

app.MapPut("/api/assistant/providers/{id}/key", async (
    string id,
    LlmApiKeyInput input,
    LlmGateway gateway,
    CancellationToken cancellationToken) =>
{
    try
    {
        await gateway.SetApiKeyAsync(id, input.ApiKey, cancellationToken);
        return Results.NoContent();
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapDelete("/api/assistant/providers/{id}/key", async (
    string id,
    LlmGateway gateway,
    CancellationToken cancellationToken) =>
{
    try
    {
        await gateway.DeleteApiKeyAsync(id, cancellationToken);
        return Results.NoContent();
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapPost("/api/assistant", async (
    AssistantRequest request,
    FundResearchService research,
    LlmGateway gateway,
    CancellationToken cancellationToken) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(request.Provider) || request.Provider.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Ok(await research.AskAsync(request, cancellationToken));
        }

        await gateway.ValidateSelectionAsync(request, cancellationToken);
        var report = await research.CreateReportAsync(request.Code, request.Market, cancellationToken);
        return Results.Ok(await gateway.AskAsync(request, report, cancellationToken));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (HttpRequestException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (LlmProviderException exception)
    {
        return Results.Json(new { error = exception.Message }, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/refresh", async (MarketMonitorService monitor, CancellationToken cancellationToken) =>
{
    await monitor.RefreshNowAsync(cancellationToken);
    return Results.Ok(new { refreshedAt = DateTimeOffset.UtcNow });
});

app.MapPost("/api/watchlist", async (
    WatchFundInput input,
    FundRepository data,
    MarketMonitorService monitor,
    CancellationToken cancellationToken) =>
{
    var code = input.Code.Trim();
    var market = input.Market.Trim().ToUpperInvariant();
    if (!Regex.IsMatch(code, "^[0-9]{6}$") || market is not ("SSE" or "SZSE" or "FUND"))
    {
        return Results.BadRequest(new { error = "请选择有效的 6 位基金代码和基金市场。" });
    }

    await data.AddWatchFundAsync(new WatchFund(code, market, input.DisplayName?.Trim() ?? string.Empty), cancellationToken);
    await monitor.RefreshNowAsync(cancellationToken);
    return Results.Ok();
});

app.MapDelete("/api/watchlist/{code}", async (string code, FundRepository data, CancellationToken cancellationToken) =>
{
    await data.RemoveWatchFundAsync(code, cancellationToken);
    return Results.Ok();
});

app.MapPost("/api/positions", async (
    PositionInput input,
    FundRepository data,
    MarketMonitorService monitor,
    CancellationToken cancellationToken) =>
{
    var code = input.Code.Trim();
    var market = input.Market?.Trim().ToUpperInvariant() ?? string.Empty;
    if (!Regex.IsMatch(code, "^[0-9]{6}$") || input.Units < 0 || input.AverageCost < 0)
    {
        return Results.BadRequest(new { error = "持仓代码、份额或成本格式不正确。" });
    }
    if (market.Length > 0 && market is not ("SSE" or "SZSE" or "FUND"))
    {
        return Results.BadRequest(new { error = "基金市场格式不正确。" });
    }

    if (market.Length > 0)
    {
        await data.AddWatchFundAsync(new WatchFund(code, market, input.DisplayName?.Trim() ?? string.Empty), cancellationToken);
    }
    await data.UpsertPositionAsync(new Position(code, input.Units, input.AverageCost), cancellationToken);
    if (market.Length > 0)
    {
        await monitor.RefreshNowAsync(cancellationToken);
    }
    return Results.Ok();
});

app.MapDelete("/api/positions/{code}", async (string code, FundRepository data, CancellationToken cancellationToken) =>
{
    await data.RemovePositionAsync(code, cancellationToken);
    return Results.Ok();
});

app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    time = DateTimeOffset.UtcNow,
    sources = new[] { "上海证券交易所", "深圳证券交易所", "天天基金公开净值" }
}));

app.MapFallbackToFile("index.html");

if (browserWindowEnabled)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var launchedBrowser = StartDesktopBrowser(localUrl);
        if (launchedBrowser is not null)
        {
            launchedBrowser.Dispose();
            return;
        }

        app.Logger.LogWarning("No supported desktop browser was found. Opening the dashboard in the default browser without automatic shutdown.");
        try
        {
            Process.Start(new ProcessStartInfo(localUrl) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            app.Logger.LogError(exception, "Failed to open the dashboard in the default browser.");
        }
    });
}

await app.RunAsync();

static Process? StartDesktopBrowser(string localUrl)
{
    foreach (var browserPath in GetDesktopBrowserPaths().Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (!File.Exists(browserPath))
        {
            continue;
        }

        var browserName = Path.GetFileNameWithoutExtension(browserPath);
        var profileDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FundQuantDashboard",
            "BrowserProfile",
            browserName);
        Directory.CreateDirectory(profileDirectory);

        var startInfo = new ProcessStartInfo
        {
            FileName = browserPath,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add($"--app={localUrl}");
        startInfo.ArgumentList.Add($"--user-data-dir={profileDirectory}");
        startInfo.ArgumentList.Add("--disable-background-mode");
        startInfo.ArgumentList.Add("--disable-session-crashed-bubble");
        startInfo.ArgumentList.Add("--no-first-run");
        startInfo.ArgumentList.Add("--no-default-browser-check");

        try
        {
            var process = Process.Start(startInfo);
            if (process is not null)
            {
                return process;
            }
        }
        catch
        {
        }
    }

    return null;
}

static IEnumerable<string> GetDesktopBrowserPaths()
{
    var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    yield return Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe");
    yield return Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe");
    yield return Path.Combine(localAppData, "Microsoft", "Edge", "Application", "msedge.exe");
    yield return Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe");
    yield return Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe");
    yield return Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe");
}
