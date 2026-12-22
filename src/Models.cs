namespace LlmWatch;

/// <summary>One model call, as sent by an application.</summary>
public record TraceIn(string App, string Model, string Outcome, int LatencyMs, int TokensIn, int TokensOut,
    double CostUsd, double RetrievalScore, string? TraceId, DateTimeOffset? At);

public record Trace(string TraceId, DateTimeOffset At, string App, string Model, string Outcome, int LatencyMs,
    int TokensIn, int TokensOut, double CostUsd, double RetrievalScore);

public static class Outcomes
{
    public const string Answered = "answered", NoAnswer = "no_answer", Ungrounded = "ungrounded", ModelError = "model_error";
    public static readonly HashSet<string> All = [Answered, NoAnswer, Ungrounded, ModelError];
}

public record Incident(string Id, string Rule, string App, string Severity, string Summary, DateTimeOffset OpenedAt)
{
    public string Status { get; init; } = "open"; // open -> acknowledged -> resolved
    public DateTimeOffset? AcknowledgedAt { get; init; }
    public DateTimeOffset? ResolvedAt { get; init; }
    public string? RootCause { get; init; }
    public string? Fix { get; init; }
}

public record ResolveIn(string RootCause, string Fix);

public record Kpis(int Requests, double ErrorRate, double GroundedRate, double NoAnswerRate, int P50Ms, int P95Ms,
    long TokensIn, long TokensOut, double CostUsd);
