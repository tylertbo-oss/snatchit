using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Imaging;

/// <summary>
/// Puts recognized text back into reading order. Windows' text recognition splits a row with wide gaps
/// (code, tables, columns of numbers) into separate pieces and lists them column by column; this joins
/// pieces that sit on the same row, left to right, and orders the rows top to bottom.
/// </summary>
public static class ReadingOrder
{
    public static List<List<int>> Rows(IReadOnlyList<RectD> boxes)
    {
        var order = Enumerable.Range(0, boxes.Count).OrderBy(i => boxes[i].Y + boxes[i].Height / 2).ToList();
        var rows = new List<(double Top, double Bottom, List<int> Items)>();
        foreach (var i in order)
        {
            var b = boxes[i];
            double mid = b.Y + b.Height / 2;
            int hit = rows.FindIndex(r =>
            {
                double h = Math.Min(r.Bottom - r.Top, b.Height);
                double overlap = Math.Min(r.Bottom, b.Bottom) - Math.Max(r.Top, b.Top);
                return overlap >= h * 0.5 && mid > r.Top && mid < r.Bottom;
            });
            if (hit < 0) rows.Add((b.Top, b.Bottom, new List<int> { i }));
            else
            {
                var r = rows[hit];
                r.Items.Add(i);
                rows[hit] = (Math.Min(r.Top, b.Top), Math.Max(r.Bottom, b.Bottom), r.Items);
            }
        }
        return rows.OrderBy(r => r.Top).Select(r => r.Items.OrderBy(i => boxes[i].X).ToList()).ToList();
    }
}
