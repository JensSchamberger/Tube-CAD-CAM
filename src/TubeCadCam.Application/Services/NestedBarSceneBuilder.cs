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

    private static bool ProfilesMatch(ProfileDefinition part, ProfileDefinition stock)
    {
        if (part is CustomProfile partCustom && stock is CustomProfile stockCustom)
            return partCustom.ProfileKey == stockCustom.ProfileKey &&
                SameLoop(partCustom.Outer, stockCustom.Outer) &&
                partCustom.Voids.Count == stockCustom.Voids.Count &&
                partCustom.Voids.Zip(stockCustom.Voids).All(pair => SameLoop(pair.First, pair.Second));

        return part == stock;
    }

    private static bool SameLoop(Polygon2 first, Polygon2 second)
    {
        int count = first.Vertices.Count;
        if (count != second.Vertices.Count) return false;

        for (int start = 0; start < count; start++)
        {
            if (first.Vertices[0] != second.Vertices[start]) continue;
            var indices = Enumerable.Range(1, count - 1);
            if (indices.All(i => first.Vertices[i] == second.Vertices[(start + i) % count]) ||
                indices.All(i => first.Vertices[i] == second.Vertices[(start + count - i) % count]))
                return true;
        }
        return false;
    }
}
