using System.Collections;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

/// <summary>Rows' heights as a plain array, the runs array: a negative number -c: the next height repeated c times; a non-negative
/// number: one row of that height. Heights as they are (no rounding).</summary>
internal static class HeightRuns
{
    /// <summary>The heights of a list another thread may shrink meanwhile: the walk ends there.</summary>
    public static double[] Of<TItem>(IReadOnlyList<TItem>? items)
    {
        var runs = new Runs();
        for (var i = 0; items is not null && i < items.Count; i++)
        {
            try
            {
                runs.Add(HeightOf(items[i]));
            }
            catch (ArgumentOutOfRangeException) { break; }
            catch (IndexOutOfRangeException) { break; }
        }
        return runs.Written();
    }

    /// <summary>The heights of a notice's own items.</summary>
    public static double[] Of(IList items)
    {
        var runs = new Runs();
        for (var i = 0; i < items.Count; i++) runs.Add(HeightOf(items[i]));
        return runs.Written();
    }

    private static double HeightOf(object? item) => item is IVirtualItem known ? known.Height : 0d;

    private sealed class Runs
    {
        private readonly List<double> _numbers = [];
        private double _height;
        private int _run;

        public void Add(double height)
        {
            if (_run > 0 && height.Equals(_height))
            {
                _run++;
                return;
            }
            End();
            _height = height;
            _run = 1;
        }

        public double[] Written()
        {
            End();
            _run = 0;
            return [.. _numbers];
        }

        private void End()
        {
            if (_run > 1) _numbers.Add(-_run);
            if (_run > 0) _numbers.Add(_height);
        }
    }
}
