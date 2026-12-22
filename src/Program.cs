using System.Security.Cryptography;
using System.Text;
using LlmWatch;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var rules = config.GetSection("Rules").Get<RuleOptions>() ?? new();
var demo = config.GetValue("Demo", false);
var apiKey = config["ApiKey"] ?? "";
var folder = config["DataFolder"] ?? "App_Data";
if (!Path.IsPathRooted(folder)) folder = Path.Combine(builder.Environment.ContentRootPath, folder);
if (demo)
{
    // The demo starts fresh each time, in its own folder so that it can never delete real data.
    folder = Path.Combine(folder, "demo");
    if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
}

var store = new Store(folder, config.GetValue("MaxTraces", 50_000));
if (demo) Demo.Seed(store, DateTimeOffset.UtcNow);

builder.Services.AddSingleton(store);
builder.Services.AddSingleton(rules);
builder.Services.AddHostedService<Evaluator>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    var h = context.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

// Writes always need the key. Without a configured key they are refused, never open.
var write = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
{
    var given = Encoding.UTF8.GetBytes(context.HttpContext.Request.Headers["X-Api-Key"].ToString());
    return apiKey.Length > 0 && CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(apiKey))
        ? await next(context)
        : Results.Json(new { error = "Missing or wrong X-Api-Key" }, statusCode: 401);
});

write.MapPost("/traces", (TraceIn t) =>
{
    var now = DateTimeOffset.UtcNow;
    var errors = new List<string>();
    if (string.IsNullOrWhiteSpace(t.App) || t.App.Length > 80) errors.Add("app is required, up to 80 characters");
    if (string.IsNullOrWhiteSpace(t.Model) || t.Model.Length > 80) errors.Add("model is required, up to 80 characters");
    if (t.TraceId?.Length > 80) errors.Add("traceId can have up to 80 characters");
    if (t.Outcome is null || !Outcomes.All.Contains(t.Outcome)) errors.Add($"outcome must be one of {string.Join(", ", Outcomes.All)}");
    if (t.LatencyMs < 0 || t.TokensIn < 0 || t.TokensOut < 0 || t.CostUsd < 0) errors.Add("numbers cannot be negative");
    if (t.At > now.AddMinutes(5)) errors.Add("at cannot be in the future");
    if (errors.Count > 0) return Results.BadRequest(new { errors });
    var trace = new Trace(t.TraceId ?? Guid.NewGuid().ToString("n"), t.At?.ToUniversalTime() ?? now, t.App!, t.Model!, t.Outcome!,
        t.LatencyMs, t.TokensIn, t.TokensOut, t.CostUsd, t.RetrievalScore);
    return store.Add(trace) ? Results.Created((string?)null, new { trace.TraceId }) : Results.Ok(new { trace.TraceId, duplicate = true });
});

write.MapPost("/incidents/{id}/acknowledge", (string id) =>
    store.Update(id, i => i.Status == "open" ? i with { Status = "acknowledged", AcknowledgedAt = DateTimeOffset.UtcNow } : null)
        is { } updated ? Results.Ok(updated) : Results.Conflict(new { error = "Not an open incident" }));

write.MapPost("/incidents/{id}/resolve", (string id, ResolveIn r) =>
{
    if (string.IsNullOrWhiteSpace(r.RootCause) || string.IsNullOrWhiteSpace(r.Fix))
        return Results.BadRequest(new { errors = new[] { "rootCause and fix are both required to resolve an incident" } });
    return store.Update(id, i => i.Status == "resolved" ? null
        : i with { Status = "resolved", ResolvedAt = DateTimeOffset.UtcNow, RootCause = r.RootCause.Trim(), Fix = r.Fix.Trim() })
        is { } updated ? Results.Ok(updated) : Results.Conflict(new { error = "Not an active incident" });
});

app.MapGet("/api/apps", () => store.Traces().Select(t => t.App).Distinct().Order());
app.MapGet("/api/incidents", () => store.Incidents());
app.MapGet("/api/summary", (string? app, int hours = 24) =>
{
    hours = Math.Clamp(hours, 1, 24 * 7);
    var now = DateTimeOffset.UtcNow;
    var all = store.Traces(app);
    var current = all.Where(t => t.At > now.AddHours(-hours)).ToList();
    var previous = all.Where(t => t.At > now.AddHours(-2 * hours) && t.At <= now.AddHours(-hours)).ToList();
    const int points = 24;
    var step = TimeSpan.FromHours((double)hours / points);
    var series = Enumerable.Range(0, points).Select(i =>
    {
        var from = now.AddHours(-hours) + i * step;
        return new { at = from, kpis = Analysis.Kpis(current.Where(t => t.At > from && t.At <= from + step).ToList()) };
    });
    return new
    {
        demo, hours, limits = rules, current = Analysis.Kpis(current), previous = Analysis.Kpis(previous),
        drift = Rules.Drift(all, rules, now), series,
    };
});
app.MapGet("/health", () => new { status = "ok" });

app.Run();

/// <summary>Checks every app against the rules once a minute.</summary>
public sealed class Evaluator(Store store, RuleOptions rules, IConfiguration config, ILogger<Evaluator> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.GetValue("EvaluateSeconds", 60)));
        do
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var app in store.Traces().GroupBy(t => t.App))
                    foreach (var breach in Rules.Evaluate(app.ToList(), rules, now))
                        if (store.Open(breach, app.Key, now) is { } i)
                            log.LogWarning("{Id} opened for {App}: {Summary}", i.Id, i.App, i.Summary);
            }
            catch (Exception e) { log.LogError(e, "Rule evaluation failed"); } // keep checking next minute
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
