using TubeCadCam.Cad;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Application.Services;

/// <summary>Reference geometry for the completed part at its assigned stock coordinates.</summary>
public sealed record NestedBarScenePart(PlacedPart Placement, TriangleMesh Body);

/// <summary>Static raw stock and completed-part meshes. Sample the plan separately to display the recorded tool point.</summary>
public sealed record NestedBarScene(NestedBarMotionPlan Plan, TriangleMesh Stock, IReadOnlyList<NestedBarScenePart> Parts, Bounds3 Bounds);

public static class NestedBarSceneBuilder
{
    private const double GeometryToleranceMm = 1e-6;
    // Independent STEP tessellations may sample the same profile at different points.
    private const double SectionMatchToleranceMm = 0.02;

    public static Result<NestedBarScene> Build(NestedBarMotionPlan plan, ProfileDefinition stockProfile,
        IReadOnlyDictionary<string, TubeModel> models)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(stockProfile);
        ArgumentNullException.ThrowIfNull(models);

        StockBar stock = plan.Assignment.Bar;
        if (stockProfile.ProfileKey != stock.ProfileKey)
            return Result<NestedBarScene>.Failure("simulation.stock-profile-mismatch",
                "Das Rohprofil passt nicht zur Stangenbelegung.");

        var stockModel = new TubeModel(new TubePart(Guid.Empty, stock.BarId, stock.MaterialId, stockProfile, stock.LengthMm), []);
        var stockScene = TubeSceneBuilder.Build(stockModel);
        if (!stockScene.IsSuccess && stockProfile is CustomProfile custom)
        {
            // STEP mesh sections can contain redundant points along straight edges. Remove them
            // for the stock extrusion so cap triangulation can avoid zero-area ears.
            var simplified = custom with
            {
                Outer = RemoveCollinearPoints(custom.Outer),
                Voids = custom.Voids.Select(RemoveCollinearPoints).ToArray(),
            };
            if (simplified.Outer != custom.Outer || !simplified.Voids.SequenceEqual(custom.Voids))
                stockScene = TubeSceneBuilder.Build(stockModel with { Part = stockModel.Part with { Profile = simplified } });
        }
        if (!stockScene.IsSuccess)
            return Result<NestedBarScene>.Failure(stockScene.Issues);

        var meshesByPart = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal);
        var parts = new List<NestedBarScenePart>(plan.Parts.Count);
        foreach (PlacedPartMotions group in plan.Parts)
        {
            PlacedPart placement = group.Placement;
            if (!models.TryGetValue(placement.PartId, out TubeModel? model) || model is null)
                return Result<NestedBarScene>.Failure("simulation.part-geometry-missing",
                    $"Für Bauteil '{placement.PartId}' liegt kein CAD-Modell vor.");
            if (!ProfilesMatch(model.Part.Profile, stockProfile) || model.Part.MaterialId != stock.MaterialId ||
                !double.IsFinite(model.Part.LengthMm) || Math.Abs(model.Part.LengthMm - placement.LengthMm) > GeometryToleranceMm)
                return Result<NestedBarScene>.Failure("simulation.part-geometry-mismatch",
                    $"Profil, Material oder Länge von Bauteil '{placement.PartId}' passen nicht zur Stangenbelegung.");

            if (!meshesByPart.TryGetValue(placement.PartId, out TriangleMesh? body))
            {
                Result<TubeScene> partScene = TubeSceneBuilder.Build(model);
                if (!partScene.IsSuccess)
                    return Result<NestedBarScene>.Failure(partScene.Issues);

                TubeScene scene = partScene.Value;
                if (scene.Failures.Count > 0 || scene.SkippedFeatures.Count > 0)
                    return Result<NestedBarScene>.Failure("simulation.part-geometry-incomplete",
                        $"Das CAD-Modell für Bauteil '{placement.PartId}' enthält Bearbeitungen ohne vollständige Körpergeometrie.");
                if (!scene.Solid.Topology.IsValidSolid || scene.Bounds.Min.X < -GeometryToleranceMm ||
                    scene.Bounds.Max.X > placement.LengthMm + GeometryToleranceMm)
                    return Result<NestedBarScene>.Failure("simulation.part-geometry-mismatch",
                        $"Der CAD-Körper für Bauteil '{placement.PartId}' ist ungültig oder überschreitet die Platzierung.");

                body = scene.Body;
                meshesByPart.Add(placement.PartId, body);
            }

            var offset = new Vector3(placement.OffsetMm, 0, 0);
            var moved = new TriangleMesh(body.Positions.Select(point => point + offset).ToArray(), body.Normals, body.Indices);
            parts.Add(new(placement, moved));
        }

        TriangleMesh stockBody = stockScene.Value.Body;
        var points = stockBody.Positions.Concat(parts.SelectMany(part => part.Body.Positions))
            .Concat(plan.Parts.SelectMany(part => part.Motions.SelectMany(motion => new[] { motion.Start, motion.End })));
        return Result<NestedBarScene>.Success(new(plan, stockBody, parts.AsReadOnly(), Bounds3.Of(points)));
    }

    private static Polygon2 RemoveCollinearPoints(Polygon2 polygon)
    {
        var points = polygon.Vertices.ToList();
        for (int i = points.Count - 1; i >= 0 && points.Count > 3; i--)
        {
            Vector2 previous = points[(i + points.Count - 1) % points.Count];
            Vector2 next = points[(i + 1) % points.Count];
            Vector2 chord = next - previous;
            Vector2 offset = points[i] - previous;
            double projection = offset.Dot(chord);
            if (projection > 0 && projection < chord.Dot(chord) &&
                Math.Abs(offset.Cross(chord)) <= Tolerance.Linear * chord.Length)
                points.RemoveAt(i);
        }

        return points.Count == polygon.Vertices.Count ? polygon : new Polygon2(points);
    }

    internal static bool ProfilesMatch(ProfileDefinition part, ProfileDefinition stock)
    {
        if (part is CustomProfile partCustom && stock is CustomProfile stockCustom)
        {
            if (partCustom.Voids.Count != stockCustom.Voids.Count || !SameLoop(partCustom.Outer, stockCustom.Outer))
                return false;
            var remaining = stockCustom.Voids.ToList();
            foreach (Polygon2 loop in partCustom.Voids)
            {
                int match = remaining.FindIndex(other => SameLoop(loop, other));
                if (match < 0)
                    return false;
                remaining.RemoveAt(match);
            }
            return true;
        }

        return part == stock;
    }

    private static bool SameLoop(Polygon2 first, Polygon2 second)
    {
        if (ReferenceEquals(first, second))
            return true;
        Bounds2 a = first.Bounds;
        Bounds2 b = second.Bounds;
        if ((a.Min - b.Min).Length > SectionMatchToleranceMm || (a.Max - b.Max).Length > SectionMatchToleranceMm)
            return false;
        return Near(first.Vertices, second.Vertices) && Near(second.Vertices, first.Vertices);

        static bool Near(IReadOnlyList<Vector2> source, IReadOnlyList<Vector2> target)
        {
            for (int i = 0; i < source.Count; i++)
            {
                Vector2 midpoint = (source[i] + source[(i + 1) % source.Count]) * 0.5;
                if (!WithinTolerance(source[i]) || !WithinTolerance(midpoint))
                    return false;
            }
            return true;

            bool WithinTolerance(Vector2 point)
            {
                for (int j = 0; j < target.Count; j++)
                {
                    Vector2 edge = target[(j + 1) % target.Count] - target[j];
                    double squaredLength = edge.Dot(edge);
                    if (squaredLength <= 0)
                        continue;
                    double t = Math.Clamp((point - target[j]).Dot(edge) / squaredLength, 0, 1);
                    Vector2 delta = point - (target[j] + edge * t);
                    if (delta.Dot(delta) <= SectionMatchToleranceMm * SectionMatchToleranceMm)
                        return true;
                }
                return false;
            }
        }
    }
}
