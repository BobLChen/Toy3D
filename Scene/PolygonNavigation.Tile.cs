using System.Buffers;
using System.Numerics;
using DotRecast.Recast;

namespace Toy3D.Scenes;

internal sealed partial class PolygonNavigation
{
    // PhysX already sampled the walkable floors, in descending order. Recast only
    // needs one open interval above each floor, plus the reachable adjacent layers.
    // Region and contour construction consume this scratch field before the next tile.
    internal sealed class TileBuffer : IDisposable
    {
        private readonly int _columns, _rows, _area, _length, _width, _height, _border, _clearance, _step;
        private bool _disposed;
        private readonly float _size;
        private readonly RcCompactCell[] _cells;
        private readonly RcCompactSpan[] _spans;
        private readonly int[] _areas;
        private readonly RcCompactSpanBuilder _builder = RcCompactSpanBuilder.NewBuilder();

        public TileBuffer(NavigationGrid grid, int border)
        {
            _columns = grid.Columns;
            _rows = grid.Rows;
            _area = _columns * _rows;
            _length = _area * grid.Levels;
            _border = border;
            _width = Math.Min(_columns, TileSize) + 2 * border;
            _height = Math.Min(_rows, TileSize) + 2 * border;
            _size = grid.CellSize;
            _clearance = Math.Max(1, (int)MathF.Ceiling(grid.Clearance / HeightUnit) - 1);
            _step = (int)MathF.Floor(grid.MaxStep / HeightUnit + 0.0001f);
            int capacity = _width * _height * grid.Levels;
            _cells = ArrayPool<RcCompactCell>.Shared.Rent(_width * _height);
            _spans = ArrayPool<RcCompactSpan>.Shared.Rent(capacity);
            _areas = ArrayPool<int>.Shared.Rent(capacity);
        }

        public RcCompactHeightfield? Build(ReadOnlySpan<float> heights, Vector3 origin, int tx, int tz)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (heights.Length != _length) throw new ArgumentException("Incorrect navigation height count.", nameof(heights));
            int x0 = tx * TileSize - _border, z0 = tz * TileSize - _border;
            var lower = origin + new Vector3(x0 * _size, 0, z0 * _size);
            var upper = lower + new Vector3(_width * _size, 200 + HeightUnit * 2, _height * _size);
            upper.Y += _clearance * HeightUnit;
            _cells.AsSpan(0, _width * _height).Clear();
            Span<int> floors = stackalloc int[8];
            int count = 0;
            for (int z = Math.Max(0, z0); z < Math.Min(_rows, z0 + _height); ++z)
            for (int x = Math.Max(0, x0); x < Math.Min(_columns, x0 + _width); ++x)
            {
                int used = 0;
                for (int i = x + z * _columns + heights.Length - _area; i >= 0; i -= _area)
                    if (float.IsFinite(heights[i]))
                        floors[used++] = Math.Max(1, (int)MathF.Round((heights[i] - lower.Y) / HeightUnit));
                if (used == 0) continue;

                int first = count;
                for (int i = 0; i < used;)
                {
                    // Each quantized floor occupies [y-1, y]. Merge touching slabs.
                    int y = floors[i++];
                    while (i < used && floors[i] <= y + 1) y = Math.Max(y, floors[i++]);
                    int ceiling = i == used ? RcRecast.RC_SPAN_MAX_HEIGHT : floors[i] - 1;
                    _builder.y = y;
                    _builder.h = ceiling - y;
                    _spans[count++] = _builder.Build();
                }
                _cells[x - x0 + (z - z0) * _width] = new(first, count - first);
            }
            if (count == 0) return null;
            Connect();
            _areas.AsSpan(0, count).Fill(RcRecast.RC_WALKABLE_AREA);
            return new()
            {
                width = _width, height = _height, borderSize = _border, spanCount = count,
                walkableHeight = _clearance, walkableClimb = _step,
                cs = _size, ch = HeightUnit, bmin = Recast(lower), bmax = Recast(upper),
                cells = _cells, spans = _spans, areas = _areas,
            };
        }

        private void Connect()
        {
            for (int z = 0; z < _height; z++)
            for (int x = 0; x < _width; x++)
            {
                var cell = _cells[x + z * _width];
                for (int i = cell.index; i < cell.index + cell.count; ++i)
                {
                    var span = _spans[i];
                    _builder.y = span.y;
                    _builder.h = span.h;
                    for (int d = 0; d < 4; ++d)
                    {
                        int nx = x + RcRecast.GetDirOffsetX(d), nz = z + RcRecast.GetDirOffsetY(d);
                        int neighbor = (uint)nx < (uint)_width && (uint)nz < (uint)_height
                            ? Reachable(span, _cells[nx + nz * _width]) : RcRecast.RC_NOT_CONNECTED;
                        RcRecast.SetCon(_builder, d, neighbor);
                    }
                    _spans[i] = _builder.Build();
                }
            }
        }

        private int Reachable(RcCompactSpan from, RcCompactCell adjacent)
        {
            for (int layer = 0; layer < adjacent.count; ++layer)
            {
                var to = _spans[adjacent.index + layer];
                if (Math.Abs(from.y - to.y) > _step) continue;
                int clearance = Math.Min(from.y + from.h, to.y + to.h) - Math.Max(from.y, to.y);
                if (clearance >= _clearance) return layer;
            }
            return RcRecast.RC_NOT_CONNECTED;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ArrayPool<RcCompactCell>.Shared.Return(_cells);
            ArrayPool<RcCompactSpan>.Shared.Return(_spans);
            ArrayPool<int>.Shared.Return(_areas);
        }
    }
}
