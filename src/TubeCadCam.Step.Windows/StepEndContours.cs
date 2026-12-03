using System.Runtime.InteropServices;
using Occt;
using TubeCadCam.Cad;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using Vector3 = TubeCadCam.Geometry.Vector3;

namespace TubeCadCam.Step.Windows;

internal static class StepEndContours
{
    public static TubeEndContours? Read(TopoDS_Shape shape, StepCoordinateTransform coordinates,
        CustomProfile section, double length)
    {
        if (!coordinates.IsAxisConfirmed)
            return null;

        const double endTolerance = 0.02;
        IReadOnlyList<Vector3>? start = null, end = null;
        double startArea = 0, endArea = 0;
        try
        {
            using var faces = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_FACE);
            while (faces.More)
            {
                using var current = faces.Current;
                faces.Next();
                using var face = new TopoDS_Face { TShape = current.TShape, Location = current.Location, Orientation = current.Orientation };
                using var surface = new BRepAdaptor_Surface(face);
                if (surface.Type != GeomAbs_SurfaceType.GeomAbs_Plane)
                    continue;

                using var plane = surface.Plane;
                using var axis = plane.Axis;
                using var direction = axis.Direction;
                double axial = Math.Abs(coordinates.ToTubeDirection(new(direction.X, direction.Y, direction.Z)).X);
                if (axial is < 0.001 or > 0.999999)
                    continue;

                using var wire = BRepTools.OuterWire(face);
                var points = StepInteriorContours.Sample(wire, face, coordinates);
                if (points is null || points.Count < 3)
                    continue;
                double minimum = points.Min(point => point.X);
                double maximum = points.Max(point => point.X);
                if (minimum < -endTolerance || maximum > length + endTolerance || maximum - minimum <= endTolerance)
                    continue;

                double area = new Polygon2(points.Select(point => new Vector2(point.Y, point.Z)).ToArray()).Area;
                if (area < section.Outer.Area * 0.8)
                    continue;
                var contour = points.Select(point => point with { X = Math.Clamp(point.X, 0, length) }).ToArray();
                if (minimum <= endTolerance && maximum < length - endTolerance && area > startArea)
                    (start, startArea) = (contour, area);
                if (maximum >= length - endTolerance && minimum > endTolerance && area > endArea)
                    (end, endArea) = (contour, area);
            }
            if (start is null || end is null)
            {
                var boundaries = StepInteriorContours.ReadSkinBoundaries(shape, coordinates, section, length);
                bool findStart = start is null, findEnd = end is null;
                foreach (var rim in boundaries)
                {
                    double minimum = rim.Min(point => point.X);
                    double maximum = rim.Max(point => point.X);
                    if (minimum < -endTolerance || maximum > length + endTolerance || maximum - minimum <= endTolerance)
                        continue;
                    double area = new Polygon2(rim.Select(point => new Vector2(point.Y, point.Z)).ToArray()).Area;
                    if (area < section.Outer.Area * 0.8)
                        continue;
                    if (findStart && minimum <= endTolerance && maximum < length / 2 && area > startArea)
                        (start, startArea) = (ClampRim(rim), area);
                    if (findEnd && maximum >= length - endTolerance && minimum > length / 2 && area > endArea)
                        (end, endArea) = (ClampRim(rim), area);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ExternalException)
        {
            System.Diagnostics.Trace.TraceWarning("STEP end contours unavailable: {0}", ex.Message);
        }
        return start is null && end is null ? null : new TubeEndContours(start, end);

        Vector3[] ClampRim(IReadOnlyList<Vector3> rim) =>
            rim.Select(point => point with { X = Math.Clamp(point.X, 0, length) }).ToArray();
    }
}
