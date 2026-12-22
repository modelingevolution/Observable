using System.Text.Json.Serialization;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

/// <summary>One change of the rows as the browser applies it to its heights: at row <paramref name="At"/>, <paramref name="Remove"/> rows go and the
/// rows of <paramref name="Insert"/> (a runs array) come.</summary>
internal readonly record struct HeightSplice(int At, int Remove, double[] Insert,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FollowEnd = false);

/// <summary>
/// The changes the items said and the browser was not told yet. Written on the thread that says a change of the items, taken by the list after a render.
/// A change counts only when it is said to the list's LAST start on its items: that start read the heights with everything said before it in them.
/// Its lock covers the list of changes alone: a change lost or counted twice would leave the browser's heights wrong for good.
/// </summary>
internal sealed class HeightChanges
{
    private readonly List<HeightSplice> _said = [];
    private object? _start;

    /// <summary>The list starts on its items: what was said to an earlier start is nothing now.</summary>
    public void Start(object start)
    {
        lock (_said)
        {
            _start = start;
            _said.Clear();
        }
    }

    /// <summary>The list starts on other items, or on the same after a reset: every row the browser holds goes, these come.</summary>
    public void Start(object start, double[] heights)
    {
        lock (_said)
        {
            _start = start;
            _said.Clear();
            _said.Add(new HeightSplice(0, int.MaxValue, heights));
        }
    }

    public void Splice(object start, int at, int remove, double[] insert, bool followEnd = false)
    {
        lock (_said)
        {
            if (ReferenceEquals(start, _start)) _said.Add(new HeightSplice(at, remove, insert, followEnd));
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
}
