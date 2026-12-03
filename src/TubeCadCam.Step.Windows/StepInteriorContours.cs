using System.Runtime.InteropServices;
using Occt;
using TubeCadCam.Cad;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using Vector3 = TubeCadCam.Geometry.Vector3;

namespace TubeCadCam.Step.Windows;

internal static class StepInteriorContours
{
    private const double JoinToleranceMm = 0.02;
    private const double ProfileToleranceMm = 0.05;

    public static IReadOnlyList<IReadOnlyList<Vector3>> Read(TopoDS_Shape shape,
        StepCoordinateTransform coordinates, CustomProfile section, double length)
    {
        if (!coordinates.IsAxisConfirmed)
            return [];

        try
        {
            return ReadClosedOpenings(shape, coordinates, section, length);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ExternalException)
        {
            System.Diagnostics.Trace.TraceWarning("STEP opening contours unavailable: {0}", ex.Message);
            return [];
        }
    }

    private static IReadOnlyList<IReadOnlyList<Vector3>> ReadClosedOpenings(TopoDS_Shape shape,
        StepCoordinateTransform coordinates, CustomProfile section, double length)
    {
        var contours = new List<IReadOnlyList<Vector3>>();
        var skinEdges = new List<SkinEdge>();
        using var faces = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_FACE);
        try
        {
            while (faces.More)
            {
                using var current = faces.Current;
                using var face = new TopoDS_Face { TShape = current.TShape, Location = current.Location, Orientation = current.Orientation };
                faces.Next();
                if (!IsLongitudinal(face, coordinates))
                    continue;

                using var outerWire = BRepTools.OuterWire(face);
                if (IsOuterSkin(face, coordinates, section))
                    CollectExteriorEdges(face, outerWire, coordinates, section, length, skinEdges, includeEnds: false);
                using var wires = new TopExp_Explorer(face, TopAbs_ShapeEnum.TopAbs_WIRE);
                while (wires.More)
                {
                    using var shapeWire = wires.Current;
                    wires.Next();
                    if (shapeWire.IsSame(outerWire))
                        continue;

                    using var wire = new TopoDS_Wire { TShape = shapeWire.TShape, Location = shapeWire.Location, Orientation = shapeWire.Orientation };
                    IReadOnlyList<Vector3>? points = Sample(wire, face, coordinates);
                    if (points is null || points.Any(point => point.X <= JoinToleranceMm || point.X >= length - JoinToleranceMm))
                        continue;
                    if (points.All(point => IsOnOuterSection(point, section)))
                        contours.Add(points);
                }
            }
            // Ordinary seams are shared by two exterior faces. An opening rim is a boundary
            // of the exterior skin, so its constituent edges occur just once in that skin.
            contours.AddRange(JoinBoundaryEdges(skinEdges.Where(edge => edge.Incidence == 1)
                .Select(edge => edge.Points).ToArray()));
        }
        finally
        {
            foreach (SkinEdge edge in skinEdges)
                edge.Shape.Dispose();
        }

        return contours.OrderBy(points => points.Min(point => point.X))
            .ThenBy(points => points.Average(point => point.Y))
            .ThenBy(points => points.Average(point => point.Z))
            .ToArray();
    }

    internal static IReadOnlyList<IReadOnlyList<Vector3>> ReadSkinBoundaries(TopoDS_Shape shape,
        StepCoordinateTransform coordinates, CustomProfile section, double length)
    {
        var skinEdges = new List<SkinEdge>();
        try
        {
            using var faces = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_FACE);
            while (faces.More)
            {
                using var current = faces.Current;
                faces.Next();
                using var face = new TopoDS_Face { TShape = current.TShape, Location = current.Location, Orientation = current.Orientation };
                if (!IsLongitudinal(face, coordinates) || !IsOuterSkin(face, coordinates, section))
                    continue;
                using var wire = BRepTools.OuterWire(face);
                CollectExteriorEdges(face, wire, coordinates, section, length, skinEdges, includeEnds: true);
            }
            return JoinBoundaryEdges(skinEdges.Where(edge => edge.Incidence == 1)
                .Select(edge => edge.Points).ToArray()).ToArray();
        }
        finally
        {
            foreach (SkinEdge edge in skinEdges)
                edge.Shape.Dispose();
        }
    }

    private sealed class SkinEdge(TopoDS_Edge shape, IReadOnlyList<Vector3> points)
    {
        public TopoDS_Edge Shape { get; } = shape;
        public IReadOnlyList<Vector3> Points { get; } = points;
        public int Incidence { get; set; } = 1;
    }

    private static bool IsOuterSkin(TopoDS_Face face, StepCoordinateTransform coordinates, CustomProfile section)
    {
        using var mesh = BRep_Tool.Triangulation(face, out var location);
        using (location)
        using (var transform = location.Transformation)
        {
            if (mesh is null || mesh.IsNULL || mesh.NbTriangles == 0)
                return false;
            // Sample across the face. The boundary alone cannot distinguish the outer skin from
            // a longitudinal cut wall whose edge happens to sit on the exterior profile.
            int stride = Math.Max(1, mesh.NbTriangles / 32);
            for (int i = 1; i <= mesh.NbTriangles; i += stride)
            {
                using var triangle = mesh.Triangle(i);
                triangle.Get(out int a, out int b, out int c);
                Vector3 center = (Point(a) + Point(b) + Point(c)) * (1.0 / 3);
                if (!IsOnOuterSection(center, section))
                    return false;
            }
            return true;

            Vector3 Point(int index)
            {
                using var node = mesh.Node(index);
                using var point = node.Transformed(transform);
                return coordinates.ToTubePoint(new(point.X, point.Y, point.Z));
            }
        }
    }

    private static void CollectExteriorEdges(TopoDS_Face face, TopoDS_Wire wire, StepCoordinateTransform coordinates,
        CustomProfile section, double length, List<SkinEdge> skinEdges, bool includeEnds)
    {
        using var mesh = BRep_Tool.Triangulation(face, out var location);
        using (location)
        using (var transform = location.Transformation)
        using (var explorer = new BRepTools_WireExplorer(wire, face))
        {
            if (mesh is null || mesh.IsNULL)
                return;
            while (explorer.More)
            {
                using var edge = explorer.Current;
                explorer.Next();
                SkinEdge? previous = skinEdges.Find(candidate => candidate.Shape.IsSame(edge));
                if (previous is not null)
                {
                    previous.Incidence++;
                    continue;
                }

                using var polygon = BRep_Tool.PolygonOnTriangulation(edge, mesh, location);
                if (polygon is null || polygon.IsNULL || polygon.NbNodes < 2)
                    continue;
                var span = new List<Vector3>(polygon.NbNodes);
                for (int i = 1; i <= polygon.NbNodes; i++)
                {
                    using var node = mesh.Node(polygon.Node(i));
                    using var point = node.Transformed(transform);
                    span.Add(coordinates.ToTubePoint(new(point.X, point.Y, point.Z)));
                }
                if (span.Any(point => (!includeEnds && (point.X <= JoinToleranceMm || point.X >= length - JoinToleranceMm)) ||
                                      !IsOnOuterSection(point, section)))
                    continue;
                skinEdges.Add(new SkinEdge(new TopoDS_Edge
                {
                    TShape = edge.TShape,
                    Location = edge.Location,
                    Orientation = edge.Orientation,
                }, span));
            }
        }
    }

    private static IEnumerable<IReadOnlyList<Vector3>> JoinBoundaryEdges(IReadOnlyList<IReadOnlyList<Vector3>> spans)
    {
        var endpoints = spans.SelectMany(span => new[] { span[0], span[^1] }).ToArray();
        (_, int[] map) = MeshTopology.Weld(endpoints, JoinToleranceMm);
        var incident = new Dictionary<int, List<int>>();
        for (int i = 0; i < map.Length; i++)
        {
            if (!incident.TryGetValue(map[i], out var edges))
                incident.Add(map[i], edges = []);
            edges.Add(i / 2);
        }

        var used = new HashSet<int>();
        for (int start = 0; start < spans.Count; start++)
        {
            if (used.Contains(start))
                continue;
            int origin = map[2 * start];
            int vertex = origin;
            int index = start;
            var loop = new List<Vector3>();
            while (incident[vertex].Count == 2 && used.Add(index))
            {
                bool forward = map[2 * index] == vertex;
                var span = spans[index];
                for (int i = loop.Count == 0 ? 0 : 1; i < span.Count; i++)
                    loop.Add(forward ? span[i] : span[span.Count - 1 - i]);
                vertex = map[(2 * index) + (forward ? 1 : 0)];
                if (vertex == origin)
                {
                    loop.RemoveAt(loop.Count - 1);
                    if (loop.Count >= 3)
                        yield return loop;
                    break;
                }
                var next = incident[vertex];
                index = next[0] == index ? next[^1] : next[0];
            }
        }
    }

    private static bool IsLongitudinal(TopoDS_Face face, StepCoordinateTransform coordinates)
    {
        using var surface = new BRepAdaptor_Surface(face);
        if (surface.Type == GeomAbs_SurfaceType.GeomAbs_Plane)
        {
            using var plane = surface.Plane;
            using var axis = plane.Axis;
            return AxialComponent(axis) < 1e-5;
        }
        if (surface.Type == GeomAbs_SurfaceType.GeomAbs_Cylinder)
        {
            using var cylinder = surface.Cylinder;
            using var axis = cylinder.Axis;
            return AxialComponent(axis) > 1 - 1e-5;
        }
        return false;

        double AxialComponent(gp_Ax1 axis)
        {
            using var direction = axis.Direction;
            return Math.Abs(coordinates.ToTubeDirection(new(direction.X, direction.Y, direction.Z)).X);
        }
    }

    internal static IReadOnlyList<Vector3>? Sample(TopoDS_Wire wire, TopoDS_Face face, StepCoordinateTransform coordinates)
    {
        using var mesh = BRep_Tool.Triangulation(face, out var location);
        using (location)
        using (var transform = location.Transformation)
        using (var edges = new BRepTools_WireExplorer(wire, face))
        {
            if (mesh is null || mesh.IsNULL)
                return null;

            var points = new List<Vector3>();
            while (edges.More)
            {
                using var edge = edges.Current;
                using var polygon = BRep_Tool.PolygonOnTriangulation(edge, mesh, location);
                if (polygon is null || polygon.IsNULL || polygon.NbNodes < 2)
                    return null;

                var span = new List<Vector3>(polygon.NbNodes);
                for (int i = 1; i <= polygon.NbNodes; i++)
                {
                    using var node = mesh.Node(polygon.Node(i));
                    using var point = node.Transformed(transform);
                    span.Add(coordinates.ToTubePoint(new(point.X, point.Y, point.Z)));
                }
                if (edges.Orientation == TopAbs_Orientation.TopAbs_REVERSED)
                    span.Reverse();

                if (points.Count > 0)
                {
                    if ((points[^1] - span[0]).Length > JoinToleranceMm)
                        span.Reverse();
                    if ((points[^1] - span[0]).Length > JoinToleranceMm)
                        return null;
                    span.RemoveAt(0);
                }
                points.AddRange(span);
                edges.Next();
            }

            if (points.Count < 4 || (points[0] - points[^1]).Length > JoinToleranceMm)
                return null;
            points.RemoveAt(points.Count - 1);
            return points;
        }
    }

    private static bool IsOnOuterSection(Vector3 point, CustomProfile section)
    {
        Vector2 p = new(point.Y, point.Z);
        double outer = Distance(section.Outer, p);
        return outer <= ProfileToleranceMm && section.Voids.All(voidLoop => Distance(voidLoop, p) > outer + ProfileToleranceMm);
    }

    private static double Distance(Polygon2 loop, Vector2 point)
    {
        double best = double.PositiveInfinity;
        for (int i = 0; i < loop.Vertices.Count; i++)
        {
            Vector2 start = loop.Vertices[i];
            Vector2 delta = loop.Vertices[(i + 1) % loop.Vertices.Count] - start;
            double lengthSquared = delta.Dot(delta);
            double progress = lengthSquared > 0 ? Math.Clamp((point - start).Dot(delta) / lengthSquared, 0, 1) : 0;
            best = Math.Min(best, (point - start - delta * progress).Length);
        }
        return best;
    }
}
