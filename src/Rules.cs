namespace LlmWatch;

public class RuleOptions
{
    public int WindowMinutes { get; set; } = 60;
    public int MinRequests { get; set; } = 20;
    public double MaxErrorRate { get; set; } = 0.05;
    public double MinGroundedRate { get; set; } = 0.9;
    public int MaxP95Ms { get; set; } = 8000;
    public double MaxTokenGrowth { get; set; } = 2.0;
    public double MaxDrift { get; set; } = 0.25;
    public int DriftMinSamples { get; set; } = 100;
}

public record Breach(string Rule, string Severity, string Summary);

public static class Rules
{
    private static string Pct(double v) => FormattableString.Invariant($"{v * 100:0.#}%");

    /// <summary>Compare the last window with the limits, and with the previous seven days.</summary>
    public static List<Breach> Evaluate(IReadOnlyCollection<Trace> traces, RuleOptions o, DateTimeOffset now)
    {
        var breaches = new List<Breach>();
        var windowStart = now.AddMinutes(-o.WindowMinutes);
        var window = traces.Where(t => t.At > windowStart && t.At <= now).ToList();
        // Few requests make noisy percentages, so stay quiet.
        if (window.Count >= o.MinRequests)
        {
            var k = Analysis.Kpis(window);
            if (k.ErrorRate > o.MaxErrorRate)
                breaches.Add(new("error-rate", "high", $"{Pct(k.ErrorRate)} of model calls failed in the last {o.WindowMinutes} minutes (limit {Pct(o.MaxErrorRate)})"));
            if (k.GroundedRate < o.MinGroundedRate)
                breaches.Add(new("grounding", "high", $"Only {Pct(k.GroundedRate)} of answers passed the citation check (minimum {Pct(o.MinGroundedRate)})"));
            if (k.P95Ms > o.MaxP95Ms)
                breaches.Add(new("latency", "medium", $"95th percentile latency is {k.P95Ms:N0} ms (limit {o.MaxP95Ms:N0} ms)"));

            var before = traces.Where(t => t.At <= windowStart && t.At > now.AddDays(-7) && t.TokensIn > 0).ToList();
            var withTokens = window.Where(t => t.TokensIn > 0).ToList();
            if (before.Count >= o.MinRequests && withTokens.Count >= o.MinRequests)
            {
                var growth = withTokens.Average(t => t.TokensIn) / before.Average(t => t.TokensIn);
                if (growth > o.MaxTokenGrowth)
                    breaches.Add(new("token-usage", "medium", $"Input tokens per call are {growth:N1} times the seven-day average (limit {o.MaxTokenGrowth:N1})"));
            }
        }
        var drift = Drift(traces, o, now);
        if (drift > o.MaxDrift)
            breaches.Add(new("drift", "medium", $"Retrieval scores have shifted: PSI {drift:N2} against the previous seven days (limit {o.MaxDrift:N2})"));
        return breaches;
    }

    /// <summary>Last 24 hours against the seven days before. Null when there is too little data.</summary>
    public static double? Drift(IReadOnlyCollection<Trace> traces, RuleOptions o, DateTimeOffset now)
    {
        var dayAgo = now.AddDays(-1);
        var current = traces.Where(t => t.At > dayAgo && t.At <= now).Select(t => t.RetrievalScore).ToList();
        var baseline = traces.Where(t => t.At <= dayAgo && t.At > now.AddDays(-8)).Select(t => t.RetrievalScore).ToList();
        return current.Count < o.DriftMinSamples || baseline.Count < o.DriftMinSamples ? null : Analysis.Psi(baseline, current);
    }
}
