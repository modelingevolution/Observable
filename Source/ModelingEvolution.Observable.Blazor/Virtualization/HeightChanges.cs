namespace ModelingEvolution.Observable.Blazor.Virtualization;

/// <summary>One change of the rows as the browser applies it to its heights: at row <paramref name="At"/>, <paramref name="Remove"/> rows go and the
/// rows of <paramref name="Insert"/> (a runs array) come.</summary>
internal readonly record struct HeightSplice(int At, int Remove, double[] Insert);

/// <summary>
/// The changes the items said and the browser was not told yet. Written on the thread that changes the items, taken by the list after a render.
/// A gesture that takes or brings many rows says one notice per row (a fold, a filter): notices that continue the last one are joined to it.
/// </summary>
internal sealed class HeightChanges
{
    private readonly List<HeightSplice> _said = [];

    public void Splice(int at, int remove, double[] insert)
    {
        lock (_said)
        {
            if (_said.Count > 0 && Joined(_said[^1], new HeightSplice(at, remove, insert)) is { } joined) _said[^1] = joined;
            else _said.Add(new HeightSplice(at, remove, insert));
        }
    }

    /// <summary>Another list: every row the browser holds goes, these come.</summary>
    public void Reset(double[] heights)
    {
        lock (_said)
        {
            _said.Clear();
            _said.Add(new HeightSplice(0, int.MaxValue, heights));
        }
    }

    public HeightSplice[] Take()
    {
        lock (_said)
        {
            HeightSplice[] taken = [.. _said];
            _said.Clear();
            return taken;
        }
    }

    // The next change as part of the last one, when it goes on where that one ended; else null.
    private static HeightSplice? Joined(HeightSplice last, HeightSplice next)
    {
        if (next.Remove == 0 && next.At == last.At + HeightRuns.CountOf(last.Insert))
            return last with { Insert = HeightRuns.Joined(last.Insert, next.Insert) };
        if (last.Insert.Length > 0 || next.Insert.Length > 0 || last.Remove == int.MaxValue) return null;
        if (next.At == last.At) return last with { Remove = last.Remove + next.Remove };
        return next.At + next.Remove == last.At ? new HeightSplice(next.At, last.Remove + next.Remove, []) : null;
    }
}
