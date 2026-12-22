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

    /// <summary>The rows an array stands for.</summary>
    public static int CountOf(double[] numbers)
    {
        var rows = 0;
        for (var i = 0; i < numbers.Length; i++)
        {
            if (numbers[i] < 0) rows -= (int)numbers[i++];
            else rows++;
        }
        return rows;
    }

    /// <summary>One array after the other, as one.</summary>
    public static double[] Joined(double[] first, double[] second)
    {
        var runs = new Runs();
        runs.Add(first);
        runs.Add(second);
        return runs.Written();
    }

    private static double HeightOf(object? item) => item is IVirtualItem known ? known.Height : 0d;

    private sealed class Runs
    {
        private readonly List<double> _numbers = [];
        private double _height;
        private int _run;

        public void Add(double height, int rows = 1)
        {
            if (_run > 0 && height.Equals(_height))
            {
                _run += rows;
                return;
            }
            End();
            _height = height;
            _run = rows;
        }

        public void Add(double[] numbers)
        {
            for (var i = 0; i < numbers.Length; i++)
            {
                if (numbers[i] < 0) Add(numbers[i + 1], -(int)numbers[i++]);
                else Add(numbers[i]);
            }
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
