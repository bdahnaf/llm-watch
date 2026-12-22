namespace LlmWatch;

/// <summary>Synthetic traffic for the public demo. The dashboard labels it as sample data.</summary>
public static class Demo
{
    public static void Seed(Store store, DateTimeOffset now)
    {
        // One closed incident, to show what a finished record looks like.
        store.Open(new("latency", "medium", "95th percentile latency is 11,240 ms (limit 8,000 ms)"), "support-copilot", now.AddDays(-4));
        store.Update("INC-0001", i => i with
        {
            Status = "resolved", AcknowledgedAt = i.OpenedAt.AddMinutes(9), ResolvedAt = i.OpenedAt.AddMinutes(74),
            RootCause = "A nightly batch job used the same model quota as live traffic, so live requests queued behind it.",
            Fix = "Moved the batch job to 02:00 and gave it a separate quota.",
        });
        var r = new Random(7);
        double Normal() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        for (var minute = 8 * 24 * 60; minute > 0; minute -= 9)
        {
            var at = now.AddMinutes(-minute + r.NextDouble());
            var today = minute < 24 * 60;     // users start asking about something new
            var lastHour = minute <= 60;      // a bad prompt release
            for (var i = 0; i < (lastHour ? 6 : 1); i++)
            {
                var score = Math.Round(Math.Clamp((today ? 1.03 : 1.12) + 0.12 * Normal(), 0.2, 1.5), 3);
                var x = r.NextDouble();
                var outcome = x < 0.012 ? Outcomes.ModelError : score < 0.95 ? Outcomes.NoAnswer
                    : r.NextDouble() < (lastHour ? 0.32 : 0.03) ? Outcomes.Ungrounded : Outcomes.Answered;
                var called = outcome != Outcomes.NoAnswer;
                int tin = called ? (int)(1400 + 220 * Normal()) : 0, tout = called ? (int)(260 + 60 * Normal()) : 0;
                store.Add(new($"demo-{minute}-{i}", at, "support-copilot", "sample-model", outcome,
                    called ? (int)Math.Max(300, 1900 + 600 * Normal()) : r.Next(5, 25), tin, tout,
                    Math.Round((tin * 1.0 + tout * 5.0) / 1e6, 6), score));
            }
        }
    }
}
