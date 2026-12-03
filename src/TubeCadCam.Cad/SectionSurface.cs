using TubeCadCam.Geometry;

namespace TubeCadCam.Cad;

/// <summary>A point on the outer surface of the section.</summary>
/// <param name="Position">Section coordinates.</param>
/// <param name="Normal">Outward unit normal of the facet that was hit.</param>
/// <param name="Tangent">Unit tangent in direction of increasing angle (counter-clockwise).</param>
/// <param name="ArcPosition">Arc length from the first outline vertex.</param>
public sealed record SurfacePoint(Vector2 Position, Vector2 Normal, Vector2 Tangent, double ArcPosition, int SegmentIndex);

/// <summary>Queries on the outer outline of a profile section: ray location and arc-length walks.</summary>
public sealed class SectionSurface
{
    private readonly IReadOnlyList<Vector2> _v;
    private readonly double[] _cum;

    public SectionSurface(Polygon2 outer)
    {
        _v = outer.AsCounterClockwise().Vertices;
        _cum = new double[_v.Count + 1];
        for (int i = 0; i < _v.Count; i++)
        {
            _cum[i + 1] = _cum[i] + _v[i].DistanceTo(_v[(i + 1) % _v.Count]);
        }
    }

    public double Perimeter => _cum[^1];
    public int SegmentCount => _v.Count;

    public (double Left, double Right)? TopFlangeBounds()
    {
        double top = _v.Max(point => point.Y);
        var points = Enumerable.Range(0, _v.Count)
            .Where(i => Math.Abs(_v[i].Y - top) < Tolerance.Weld &&
                Math.Abs(_v[(i + 1) % _v.Count].Y - top) < Tolerance.Weld)
            .SelectMany(i => new[] { _v[i].X, _v[(i + 1) % _v.Count].X }).ToArray();
        return points.Length == 0 ? null : (points.Min(), points.Max());
    }

    public ProfileFacePlacement? TopFlangeAt(double offset)
    {
        if (TopFlangeBounds() is not { } flange || !double.IsFinite(offset) ||
            offset <= 0 || offset >= flange.Right - flange.Left)
            return null;
        double x = flange.Left + offset;
        double top = _v.Max(point => point.Y);
        for (int i = 0; i < _v.Count; i++)
        {
            Vector2 a = _v[i], b = _v[(i + 1) % _v.Count];
            if (Math.Abs(a.Y - top) >= Tolerance.Weld || Math.Abs(b.Y - top) >= Tolerance.Weld || a.X == b.X)
                continue;
            double fraction = (x - a.X) / (b.X - a.X);
            if (fraction is >= 0 and <= 1)
                return new(i, fraction);
        }
        return null;
    }

    public double? MaterialDepth(SurfacePoint entry)
    {
        Vector2 direction = entry.Normal * -1;
        double nearest = double.PositiveInfinity;
        for (int i = 0; i < _v.Count; i++)
        {
            Vector2 edge = Edge(i);
            double cross = direction.Cross(edge);
            if (Math.Abs(cross) < Tolerance.Linear)
                continue;
            Vector2 offset = _v[i] - entry.Position;
            double depth = offset.Cross(edge) / cross;
            double fraction = offset.Cross(direction) / cross;
            if (depth > Tolerance.Weld && fraction >= -Tolerance.Linear && fraction <= 1 + Tolerance.Linear)
                nearest = Math.Min(nearest, depth);
        }
        return double.IsFinite(nearest) ? nearest : null;
    }

    public SurfacePoint? Locate(double angleDeg, ProfileFacePlacement? placement) =>
        placement is null ? Locate(angleDeg) : LocateFace(placement);

    public SurfacePoint? LocateFace(ProfileFacePlacement placement)
    {
        int i = placement.SegmentIndex;
        if (i < 0 || i >= _v.Count || !double.IsFinite(placement.Fraction) || placement.Fraction is < 0 or > 1)
            return null;
        Vector2 edge = Edge(i);
        Vector2 tangent = edge.Normalized();
        return new(_v[i] + edge * placement.Fraction, new(tangent.Y, -tangent.X), tangent,
            _cum[i] + placement.Fraction * edge.Length, i);
    }

    public ProfileFacePlacement? PickFace(Vector2 position, double tolerance)
    {
        ProfileFacePlacement? best = null;
        double closest = tolerance;
        for (int i = 0; i < _v.Count; i++)
        {
            Vector2 edge = Edge(i);
            double fraction = (position - _v[i]).Dot(edge) / edge.Dot(edge);
            if (fraction <= 0 || fraction >= 1)
                continue;
            double distance = position.DistanceTo(_v[i] + edge * fraction);
            if (distance < closest)
            {
                closest = distance;
                best = new(i, fraction);
            }
        }
        return best;
    }

    public ProfileFacePlacement? DefaultFace(double minOffset, double maxOffset)
    {
        ProfileFacePlacement? best = null;
        double clearance = 0;
        double visibility = double.NegativeInfinity;
        for (int i = 0; i < _v.Count; i++)
        {
            Vector2 edge = Edge(i);
            Vector2 tangent = edge.Normalized();
            double origin = _v[i].Dot(tangent);
            double[] breaks = _v.Select(vertex => vertex.Dot(tangent) - origin)
                .Where(offset => offset > Tolerance.Linear && offset < edge.Length - Tolerance.Linear)
                .Append(0).Append(edge.Length).Distinct().Order().ToArray();
            for (int j = 1; j < breaks.Length; j++)
            {
                double free = (breaks[j] - breaks[j - 1]) - (maxOffset - minOffset);
                double facing = tangent.Y * -0.75 - tangent.X * 0.45;
                if (free <= Tolerance.Weld || free < clearance - Tolerance.Weld ||
                    (Math.Abs(free - clearance) <= Tolerance.Weld && facing <= visibility))
                    continue;
                clearance = free;
                visibility = facing;
                double offset = (breaks[j - 1] + breaks[j] - minOffset - maxOffset) / 2;
                if (offset > 0 && offset < edge.Length)
                    best = new(i, offset / edge.Length);
            }
        }
        return best;
    }

    /// <summary>Finds the narrow cardinal direction through the centered web of a symmetric open section.</summary>
    public double? CenteredWebAngle()
    {
        int recesses = Enumerable.Range(0, _v.Count).Count(i =>
            Edge(i).Normalized().Cross(Edge((i + 1) % _v.Count).Normalized()) < -Tolerance.Weld);
        if (recesses < 4)
            return null;

        double? y = HalfSpan(0, 180);
        double? z = HalfSpan(90, 270);
        if (y is not { } horizontal || z is not { } vertical)
            return null;
        if (horizontal < vertical / 3)
            return 180;
        return vertical < horizontal / 3 ? 90 : null;

        double? HalfSpan(double first, double opposite)
        {
            double? a = Locate(first)?.Position.Length;
            double? b = Locate(opposite)?.Position.Length;
            return a is { } positive && b is { } negative && Math.Abs(positive - negative) < Math.Max(positive, negative) * 0.1
                ? (positive + negative) / 2
                : null;
        }
    }

    /// <summary>
    /// Casts a ray from the section origin in direction <paramref name="angleDeg"/> and returns the farthest outline hit
    /// (the outer surface), or null if the ray misses the outline (e.g. towards the opening of a U profile).
    /// </summary>
    public SurfacePoint? Locate(double angleDeg)
    {
        Vector2 d = TubeCoordinateSystem.Direction(angleDeg);
        double bestT = double.NegativeInfinity;
        SurfacePoint? best = null;
        for (int i = 0; i < _v.Count; i++)
        {
            Vector2 a = _v[i], b = _v[(i + 1) % _v.Count];
            Vector2 e = b - a;
            double denom = d.Cross(e);
            if (Math.Abs(denom) < 1e-12)
            {
                continue;
            }

            double t = a.Cross(e) / denom;       // along ray
            double s = a.Cross(d) / denom;       // along segment
            if (t > 1e-9 && s >= -1e-12 && s <= 1 + 1e-12 && t > bestT)
            {
                Vector2 tangent = e.Normalized();
                bestT = t;
                best = new SurfacePoint(d * t, new Vector2(tangent.Y, -tangent.X), tangent,
                    _cum[i] + (s * e.Length), i);
            }
        }

        return best;
    }

    /// <summary>
    /// Walks <paramref name="distance"/> of arc length from a surface point in one direction (+1 / -1) and returns
    /// the largest single-vertex turning angle (deg) and the accumulated turning (deg) on the way.
    /// </summary>
    public (double MaxTurnDeg, double TotalTurnDeg) Walk(SurfacePoint from, double distance, int direction)
    {
        int n = _v.Count;
        double remaining = distance, maxTurn = 0, total = 0;
        int seg = from.SegmentIndex;
        double toEnd = direction > 0 ? _cum[seg + 1] - from.ArcPosition : from.ArcPosition - _cum[seg];
        remaining -= toEnd;
        int guard = 0;
        while (remaining > 0 && guard++ < n)
        {
            int next = direction > 0 ? (seg + 1) % n : (seg + n - 1) % n;
            Vector2 e1 = Edge(seg), e2 = Edge(next);
            double turn = Math.Abs(Math.Atan2(e1.Cross(e2), e1.Dot(e2))) * 180.0 / Math.PI;
            maxTurn = Math.Max(maxTurn, turn);
            total += turn;
            remaining -= _cum[next + 1] - _cum[next];
            seg = next;
        }

        return (maxTurn, total);
    }

    private Vector2 Edge(int i) => _v[(i + 1) % _v.Count] - _v[i];

    /// <summary>Arc-length distance on the closed outline between two arc positions (shortest way round).</summary>
    public double ArcDistance(double s1, double s2)
    {
        double d = Math.Abs(s1 - s2) % Perimeter;
        return Math.Min(d, Perimeter - d);
    }
}
