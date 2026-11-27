using Occt;
using TubeCadCam.Geometry;
using Vector3 = TubeCadCam.Geometry.Vector3;

namespace TubeCadCam.Step.Windows;

internal sealed class TubeAxisDetector
{
    private const double AngularTolerance = 1e-5;
    private const int MaxPlaneDirections = 12;
    private const double MinimumSupport = 0.5;
    private const double MinimumLead = 0.1;

    private readonly List<(Vector3 Direction, double Area)> _planes = [];
    private readonly List<(Vector3 Direction, double Area)> _cylinders = [];
    private double _totalArea;

    public void Observe(TopoDS_Face face)
    {
        BRepGProp.SurfaceProperties(face, out var properties, 1e-7);
        using var areaProperties = properties;
        double area = areaProperties.Mass;
        if (!double.IsFinite(area) || area <= 0) return;
        _totalArea += area;

        using var surface = new BRepAdaptor_Surface(face);
        switch (surface.Type)
        {
            case GeomAbs_SurfaceType.GeomAbs_Plane:
                using (var plane = surface.Plane)
                using (var axis = plane.Axis)
                    AddDirection(_planes, ReadDirection(axis), area);
                break;
            case GeomAbs_SurfaceType.GeomAbs_Cylinder:
                using (var cylinder = surface.Cylinder)
                using (var axis = cylinder.Axis)
                    AddDirection(_cylinders, ReadDirection(axis), area);
                break;
        }
    }

    public TubeAxisFrame? Resolve()
    {
        var planeDirections = _planes.OrderByDescending(plane => plane.Area).Take(MaxPlaneDirections).ToArray();
        var candidates = new List<(Vector3 Direction, double Area)>(_cylinders);
        for (int i = 0; i < planeDirections.Length; i++)
        {
            for (int j = i + 1; j < planeDirections.Length; j++)
            {
                Vector3 intersection = planeDirections[i].Direction.Cross(planeDirections[j].Direction);
                if (intersection.Length > AngularTolerance)
                    AddDirection(candidates, intersection.Normalized(), 0);
            }
        }

        var ranked = candidates
            .Select(candidate => (candidate.Direction, Support(candidate.Direction)))
            .OrderByDescending(candidate => candidate.Item2)
            .Take(2)
            .ToArray();
        if (ranked.Length == 0 || ranked[0].Item2 <= _totalArea * MinimumSupport)
            return null;
        if (ranked.Length > 1 && ranked[0].Item2 - ranked[1].Item2 < _totalArea * MinimumLead)
            return null;

        Vector3 direction = ranked[0].Direction;
        Vector3 across = _planes.Where(plane => Perpendicular(plane.Direction, direction))
            .OrderByDescending(plane => plane.Area)
            .FirstOrDefault().Direction;
        return TubeAxisFrame.FromDirection(direction, across);
    }

    private double Support(Vector3 candidate) =>
        _planes.Where(plane => Perpendicular(plane.Direction, candidate)).Sum(plane => plane.Area) +
        _cylinders.Where(cylinder => Parallel(cylinder.Direction, candidate)).Sum(cylinder => cylinder.Area);

    private static bool Parallel(Vector3 a, Vector3 b) => a.Cross(b).Length <= AngularTolerance;
    private static bool Perpendicular(Vector3 a, Vector3 b) => Math.Abs(a.Dot(b)) <= AngularTolerance;

    private static Vector3 ReadDirection(gp_Ax1 axis)
    {
        using var direction = axis.Direction;
        return new(direction.X, direction.Y, direction.Z);
    }

    private static void AddDirection(List<(Vector3 Direction, double Area)> groups, Vector3 direction, double area)
    {
        int index = groups.FindIndex(group => Parallel(group.Direction, direction));
        if (index < 0)
            groups.Add((direction, area));
        else
            groups[index] = (groups[index].Direction, groups[index].Area + area);
    }
}

internal readonly record struct TubeAxisFrame(Vector3 X, Vector3 Y, Vector3 Z)
{
    private static readonly Vector3 WorldX = new(1, 0, 0);
    private static readonly Vector3 WorldY = new(0, 1, 0);
    private static readonly Vector3 WorldZ = new(0, 0, 1);

    public Vector3 Project(Vector3 value) => new(X.Dot(value), Y.Dot(value), Z.Dot(value));

    public static TubeAxisFrame FromDirection(Vector3 axis, Vector3 across)
    {
        TubeAxisFrame global = FromGlobalBounds(new(
            Vector3.Zero, new Vector3(Math.Abs(axis.X), Math.Abs(axis.Y), Math.Abs(axis.Z))));
        Vector3 x = axis.Dot(global.X) < 0 ? axis * -1 : axis;
        if (across == Vector3.Zero) across = global.Y;
        Vector3 y = (across - x * across.Dot(x)).Normalized();
        return new(x, y, x.Cross(y));
    }

    public static TubeAxisFrame FromGlobalBounds(Bounds3 bounds)
    {
        Vector3 extent = bounds.Max - bounds.Min;
        if (extent.X >= extent.Y && extent.X >= extent.Z) return new(WorldX, WorldY, WorldZ);
        if (extent.Y >= extent.Z) return new(WorldY, WorldZ, WorldX);
        return new(WorldZ, WorldX, WorldY);
    }
}
