using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;

namespace TubeCadCam.Step.Windows;

internal static class MeshSection
{
    public static CustomProfile Extract(TriangleMesh mesh, double x)
    {
        var segments = new List<(Vector2 A, Vector2 B)>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            Vector3[] vertices = mesh.Indices.Skip(i).Take(3).Select(j => mesh.Positions[j]).ToArray();
            var hits = new List<Vector2>();
            for (int j = 0; j < 3; j++)
            {
                Vector3 a = vertices[j], b = vertices[(j + 1) % 3];
                if ((a.X <= x && b.X > x) || (b.X <= x && a.X > x))
                {
                    Vector3 p = a + ((b - a) * ((x - a.X) / (b.X - a.X)));
                    hits.Add(new(p.Y, p.Z));
                }
            }
            if (hits.Count == 2 && (hits[0] - hits[1]).Length > 1e-7) segments.Add((hits[0], hits[1]));
        }
        var loops = new List<Polygon2>();
        while (segments.Count > 0)
        {
            var first = segments[0];
            segments.RemoveAt(0);
            var points = new List<Vector2> { first.A, first.B };
            while ((points[^1] - points[0]).Length > 1e-5)
            {
                int next = segments.FindIndex(s => (s.A - points[^1]).Length < 1e-5 || (s.B - points[^1]).Length < 1e-5);
                if (next < 0) throw new InvalidOperationException("Der STEP-Querschnitt konnte nicht geschlossen werden.");
                var segment = segments[next];
                segments.RemoveAt(next);
                points.Add((segment.A - points[^1]).Length < 1e-5 ? segment.B : segment.A);
            }
            points.RemoveAt(points.Count - 1);
            if (points.Count >= 3) loops.Add(new Polygon2(points));
        }
        if (loops.Count == 0) throw new InvalidOperationException("Kein geschlossener STEP-Querschnitt gefunden.");
        loops = loops.OrderByDescending(p => p.Area).ToList();
        return new CustomProfile("STEP-Querschnitt (Bauteilmitte)", loops[0], loops.Skip(1).ToArray());
    }
}
