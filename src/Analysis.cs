namespace LlmWatch;

/// <summary>Pure calculations, so they are easy to check by hand.</summary>
public static class Analysis
{
    public static Kpis Kpis(IReadOnlyCollection<Trace> t)
    {
        if (t.Count == 0) return new(0, 0, 0, 0, 0, 0, 0, 0, 0);
        double n = t.Count;
        int Count(string outcome) => t.Count(x => x.Outcome == outcome);
        // Of the answers the model did produce, how many passed the citation check?
        int answered = Count(Outcomes.Answered), produced = answered + Count(Outcomes.Ungrounded);
        var latency = t.Select(x => x.LatencyMs).Order().ToArray();
        return new(t.Count, Math.Round(Count(Outcomes.ModelError) / n, 4), produced == 0 ? 1 : Math.Round((double)answered / produced, 4),
            Math.Round(Count(Outcomes.NoAnswer) / n, 4), Percentile(latency, 0.50), Percentile(latency, 0.95),
            t.Sum(x => (long)x.TokensIn), t.Sum(x => (long)x.TokensOut), Math.Round(t.Sum(x => x.CostUsd), 4));
    }

    /// <summary>Nearest-rank percentile of a sorted array.</summary>
    public static int Percentile(int[] sorted, double p) =>
        sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];

    /// <summary>
    /// Population Stability Index between two samples, using the baseline's quintiles as bins.
    /// Common reading: under 0.1 stable, 0.1 to 0.25 worth a look, over 0.25 a real shift.
    /// </summary>
    public static double Psi(IEnumerable<double> baseline, IEnumerable<double> current, int bins = 5)
    {
        var b = baseline.Order().ToArray();
        var c = current.ToArray();
        if (b.Length == 0 || c.Length == 0) return 0;
        var edges = Enumerable.Range(1, bins - 1).Select(i => b[i * b.Length / bins]).Distinct().ToArray();
        double[] Shares(double[] xs)
        {
            var counts = new double[edges.Length + 1];
            foreach (var x in xs) counts[edges.Count(e => x >= e)]++;
            // Half a count per bin keeps an empty bin from giving an infinite result.
            return counts.Select(k => (k + 0.5) / (xs.Length + 0.5 * counts.Length)).ToArray();
        }
        return Math.Round(Shares(c).Zip(Shares(b), (x, y) => (x - y) * Math.Log(x / y)).Sum(), 3);
    }
}
