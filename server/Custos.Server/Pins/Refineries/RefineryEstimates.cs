namespace Custos.Server.Pins.Refineries;

/// <summary>The input of one player in a queue, as the player's last upload showed it.</summary>
/// <param name="Source">The source material that was left.</param>
/// <param name="Seconds">The seconds that the input needed then.</param>
/// <param name="At">The last upload of the player.</param>
internal sealed record RefineryInput(int Source, int Seconds, DateTimeOffset At);

/// <summary>The estimate of one recipe of an output at a time.</summary>
/// <param name="Left">The input of each player that is left, in the order of the inputs.</param>
/// <param name="Refined">The refined material in the output.</param>
internal sealed record RefineryEstimate(IReadOnlyList<int> Left, int Refined)
{
    public int Pending => Left.Sum();
}

/// <summary>
/// The estimate of a refinery queue after its last upload (issue #217). The inputs of the players
/// run in parallel, each at its own rate: its source in its seconds. The output grows by the source
/// used divided by the ratio of the recipe, up to the limit. A full output stops all inputs of the
/// queue.
/// </summary>
internal static class RefineryEstimates
{
    /// <param name="inputs">The inputs of the players.</param>
    /// <param name="refined">The refined material in the output at <paramref name="at"/>.</param>
    /// <param name="at">The last upload of the queue: the newest upload of its players.</param>
    /// <param name="ratio">The source material for one refined material.</param>
    /// <param name="limit">The limit of the output, or <c>null</c> when it is not known.</param>
    /// <param name="now">The time of the estimate.</param>
    public static RefineryEstimate Estimate(
        IReadOnlyList<RefineryInput> inputs,
        int refined,
        DateTimeOffset at,
        int ratio,
        int? limit,
        DateTimeOffset now
    )
    {
        // The source of each input that is left at the last upload of the queue, and the source
        // that it can use after it.
        var left = inputs.Select(i => LeftAt(i, at)).ToList();
        var used = inputs.Select((i, n) => Math.Min(left[n], Use(i, at, now))).ToList();
        var room = limit is { } max ? Math.Max(0, max - refined) * (double)ratio : double.MaxValue;
        var total = used.Sum();
        var share = total > room ? room / total : 1;
        return new RefineryEstimate(
            [.. left.Select((l, n) => (int)Math.Ceiling(l - used[n] * share))],
            refined + (int)Math.Floor(total * share / ratio)
        );
    }

    /// <summary>The source of an input that is left at a time, when it ran from its
    /// upload.</summary>
    private static double LeftAt(RefineryInput input, DateTimeOffset time) =>
        input.Seconds <= 0
            ? 0
            : input.Source
                * Math.Max(0, 1 - Math.Max(0, (time - input.At).TotalSeconds) / input.Seconds);

    /// <summary>The source that an input can use from <paramref name="from"/> to <paramref
    /// name="to"/>, at its rate. An input without seconds is done.</summary>
    private static double Use(RefineryInput input, DateTimeOffset from, DateTimeOffset to) =>
        input.Seconds <= 0
            ? 0
            : (double)input.Source / input.Seconds * Math.Max(0, (to - from).TotalSeconds);
}
