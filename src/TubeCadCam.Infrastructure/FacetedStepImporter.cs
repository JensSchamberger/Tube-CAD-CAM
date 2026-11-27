using System.Globalization;
using System.Text.RegularExpressions;
using TubeCadCam.Application.Ports;
using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;

namespace TubeCadCam.Infrastructure;

/// <summary>Imports millimetre, axis-aligned faceted STEP prisms after checking every face.</summary>
public sealed class FacetedStepImporter : IStepImporter
{
    private sealed record Entity(string Type, string Body);
    private static int[] References(string body) => Regex.Matches(body, @"#(\d+)")
        .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();

    public async Task<Result<TubeModel>> ImportAsync(Stream step, CancellationToken ct = default)
    {
        using var reader = new StreamReader(step, leaveOpen: true);
        string text = await reader.ReadToEndAsync(ct);
        ct.ThrowIfCancellationRequested();
        try
        {
            return Result<TubeModel>.Success(Parse(text));
        }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            return Result<TubeModel>.Failure("step.unsupported-geometry", ex.Message);
        }
    }

    private static TubeModel Parse(string text)
    {
        if (!text.Contains("ISO-10303-21;") || !text.Contains("END-ISO-10303-21;"))
            throw new FormatException("Die Datei ist keine vollständige STEP-Part21-Datei.");
        text = Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);
        if (!Regex.IsMatch(text, @"SI_UNIT\s*\(\s*\.MILLI\.\s*,\s*\.METRE\.\s*\)") ||
            text.Contains("CONVERSION_BASED_UNIT") || text.Contains("MAPPED_ITEM"))
            throw new FormatException("Dieser Import unterstützt Millimeter und direkt gespeicherte Geometrie.");
        var entities = new Dictionary<int, Entity>();
        foreach (Match match in Regex.Matches(text, @"#(\d+)\s*=\s*([A-Z_]+)\s*\((.*?)\)\s*;", RegexOptions.Singleline))
            entities.Add(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), new(match.Groups[2].Value, match.Groups[3].Value));
        Entity[] solids = entities.Values.Where(e => e.Type is "FACETED_BREP" or "MANIFOLD_SOLID_BREP").ToArray();
        if (solids.Length != 1 || solids[0].Type != "FACETED_BREP")
            throw new FormatException("Der Import unterstützt derzeit einen geraden FACETED_BREP-Körper. STEP mit Kurvenflächen benötigt den B-Rep-Importer.");
        Entity Get(int id, string type)
        {
            Entity entity = entities[id];
            if (entity.Type != type) throw new FormatException($"STEP-Element {entity.Type} wird hier nicht unterstützt.");
            return entity;
        }
        Vector3 Point(int id)
        {
            string body = Get(id, "CARTESIAN_POINT").Body;
            int start = body.LastIndexOf('(');
            double[] values = body[(start + 1)..].TrimEnd(')', ' ', '\r', '\n').Split(',')
                .Select(v => double.Parse(v.Trim().Replace('D', 'E'), CultureInfo.InvariantCulture)).ToArray();
            if (values.Length != 3 || values.Any(v => !double.IsFinite(v))) throw new FormatException("Ungültiger STEP-Punkt.");
            return new(values[0], values[1], values[2]);
        }
        var faces = new List<Vector3[]>();
        Entity shell = Get(References(solids[0].Body).Single(), "CLOSED_SHELL");
        foreach (int faceId in References(shell.Body))
        {
            Entity face = Get(faceId, "FACE");
            int[] bounds = References(face.Body);
            if (bounds.Length != 1) throw new FormatException("Flächen mit Innenkonturen werden noch nicht unterstützt.");
            Entity bound = Get(bounds[0], "FACE_OUTER_BOUND");
            Entity loop = Get(References(bound.Body).Single(), "POLY_LOOP");
            faces.Add(References(loop.Body).Select(Point).ToArray());
        }
        Vector3[] points = faces.SelectMany(f => f).Distinct().ToArray();
        double Coord(Vector3 p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
        foreach (int axis in Enumerable.Range(0, 3).OrderByDescending(a => points.Max(p => Coord(p, a)) - points.Min(p => Coord(p, a))))
        {
            double low = points.Min(p => Coord(p, axis)), high = points.Max(p => Coord(p, axis));
            bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
            Vector2 Project(Vector3 p) => axis switch { 0 => new(p.Y, p.Z), 1 => new(p.Z, p.X), _ => new(p.X, p.Y) };
            Vector3[][] ends = faces.Where(f => f.All(p => Near(Coord(p, axis), low))).ToArray();
            Vector3[][] tops = faces.Where(f => f.All(p => Near(Coord(p, axis), high))).ToArray();
            if (ends.Length != 1 || tops.Length != 1 || high - low <= 1e-6) continue;
            Vector2[] outline = ends[0].Select(Project).ToArray();
            bool Same(Vector2 a, Vector2 b) => (a - b).Length < 1e-6;
            if (outline.Length < 3 || faces.Count != outline.Length + 2 ||
                tops[0].Length != outline.Length || !tops[0].All(p => outline.Any(q => Same(q, Project(p))))) continue;
            var sides = faces.Except(ends).Except(tops).ToList();
            bool valid = true;
            for (int i = 0; i < outline.Length; i++)
            {
                Vector2 a = outline[i], b = outline[(i + 1) % outline.Length];
                int side = sides.FindIndex(f => f.Length == 4 &&
                    f.All(p => (Near(Coord(p, axis), low) || Near(Coord(p, axis), high)) && (Same(Project(p), a) || Same(Project(p), b))) &&
                    IsRectangularBoundary(f.Select(p => (Near(Coord(p, axis), low), Same(Project(p), a))).ToArray()));
                if (side < 0) { valid = false; break; }
                sides.RemoveAt(side);
            }
            if (!valid) continue;
            var profile = new CustomProfile("STEP-Profil", new Polygon2(outline), []);
            var model = new TubeModel(new TubePart(Guid.NewGuid(), "STEP-Import", "Unbekannt", profile, high - low), []);
            if (model.Validate().Any(i => i.Severity == IssueSeverity.Error)) continue;
            return model;
        }
        throw new FormatException("Der Körper ist kein unterstütztes gerades, achsparalleles Polygonprofil.");
    }

    private static bool IsRectangularBoundary((bool AtStart, bool AtFirstVertex)[] corners)
    {
        if (corners.Distinct().Count() != 4) return false;
        for (int i = 0; i < corners.Length; i++)
        {
            var (atStart, atFirstVertex) = corners[i];
            var next = corners[(i + 1) % corners.Length];
            if (atStart != next.AtStart && atFirstVertex != next.AtFirstVertex) return false;
        }
        return true;
    }
}
