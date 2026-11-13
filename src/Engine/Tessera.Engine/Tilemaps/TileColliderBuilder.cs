namespace Tessera.Tilemaps;

/// <summary>A rectangle of whole cells: top-left cell (<see cref="Column"/>, <see cref="Row"/>) and its size in cells.</summary>
/// <param name="Column">Left-most column.</param>
/// <param name="Row">Top-most row (row 0 is the top row of the map).</param>
/// <param name="Width">Width in cells (>= 1).</param>
/// <param name="Height">Height in cells (>= 1).</param>
public readonly record struct TileRect(int Column, int Row, int Width, int Height);

/// <summary>
/// Merges solid grid cells into a small number of rectangles for collision. The algorithm is greedy and deterministic:
/// each row is split into horizontal runs of solid cells, then a run is merged into the rectangle directly above it when
/// that rectangle has exactly the same start column and width. A filled N×M block becomes one rectangle; an L shape
/// becomes two. Runs in O(cells) time and allocates only the output list (plus two small index lists it reuses).
/// </summary>
public sealed class TileColliderBuilder
{
    private List<int> _open = new(16);
    private List<int> _next = new(16);

    /// <summary>
    /// Builds rectangles covering exactly the cells where <paramref name="solid"/> is true.
    /// </summary>
    /// <param name="solid">Row-major solidity grid; its length should be <paramref name="columns"/> × <paramref name="rows"/>
    /// (missing cells count as empty).</param>
    /// <param name="columns">Grid width in cells.</param>
    /// <param name="rows">Grid height in cells.</param>
    /// <param name="output">Receives the rectangles (cleared first).</param>
    public void Build(ReadOnlySpan<bool> solid, int columns, int rows, List<TileRect> output)
    {
        output.Clear();
        _open.Clear();
        if (columns <= 0 || rows <= 0) return;

        for (int r = 0; r < rows; r++)
        {
            _next.Clear();
            int openIdx = 0;
            int rowStart = r * columns;
            int c = 0;
            while (c < columns)
            {
                int i = rowStart + c;
                if (i >= solid.Length || !solid[i]) { c++; continue; }
                int start = c;
                while (c < columns && rowStart + c < solid.Length && solid[rowStart + c]) c++;
                int width = c - start;

                // _open is sorted by start column; skip rectangles that start before this run (they end here).
                while (openIdx < _open.Count && output[_open[openIdx]].Column < start) openIdx++;
                if (openIdx < _open.Count)
                {
                    var rect = output[_open[openIdx]];
                    if (rect.Column == start && rect.Width == width)
                    {
                        output[_open[openIdx]] = rect with { Height = rect.Height + 1 };
                        _next.Add(_open[openIdx]);
                        openIdx++;
                        continue;
                    }
                }
                output.Add(new TileRect(start, r, width, 1));
                _next.Add(output.Count - 1);
            }
            (_open, _next) = (_next, _open);
        }
    }
}
