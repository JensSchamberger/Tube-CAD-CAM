using TubeCadCam.Cad;
using TubeCadCam.Cam;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Application.Services;

public sealed record NestedBarPreviewSettings(double KerfMm, double StartTrimMm, double EndTrimMm, double SeparationLeadInMm = 0)
{
    public bool ShareMatchingMiters { get; init; }

    internal NestingSettings ToNestingSettings() =>
        new(KerfMm + SeparationLeadInMm, StartTrimMm, EndTrimMm, SeparationLeadInMm);

    internal bool HasValidSeparationLeadIn =>
        double.IsFinite(SeparationLeadInMm) && SeparationLeadInMm >= 0 &&
        double.IsFinite(KerfMm + 2 * SeparationLeadInMm) &&
        (SeparationLeadInMm == 0 || StartTrimMm == 0 || StartTrimMm >= SeparationLeadInMm + KerfMm);

    internal const string LeadInError = "Plasma-Anschnitt und Startbeschnitt prüfen. Ein Startbeschnitt muss Platz für Anschnitt und Schnittspalt lassen.";
}
public sealed record NestedBarPreviewPlacement(string PartId, double OffsetMm, double LengthMm);
public sealed class NestedBarBatch
{
    internal NestedBarBatch(NestingResult result)
    {
        Assignments = result.Assignments;
        PartCounts = Assignments.Select(bar => bar.Placed.Count).ToArray();
        UnplacedQuantity = result.Unplaced.Sum(part => part.Quantity);
    }

    internal IReadOnlyList<BarAssignment> Assignments { get; }
    public IReadOnlyList<int> PartCounts { get; }
    public int UnplacedQuantity { get; }
}
public sealed record NestedBarInteriorCut(int Number, Vector3 Start, int SegmentCount)
{
    public double StartX => Start.X;
}
public sealed record NestedBarCutReference(int PlacementIndex, int ContourIndex);
public sealed record NestedBarCut(int Number, NestedBarCutReference Reference, Vector3 Start, bool IsSeparation, bool IsOpen, double BevelAngle)
{
    public double StartX => Start.X;
    public string Label => $"Teil {Reference.PlacementIndex + 1} · {(IsSeparation ? "Trennschnitt" : IsOpen ? "Ausklinkung" : "Innenkontur")}" +
        (BevelAngle == 0 ? "" : $" · Fase {BevelAngle:0.##}°");
}
public sealed record NestedBarPreviewMotion(Vector3 Start, Vector3 End, MotionKind Kind, int PlacementIndex)
{
    public NestedBarCutReference? CompletedContour { get; init; }
    public double BevelAngle { get; init; }
    public bool IsRapid => Kind == MotionKind.Rapid;
    public bool IsCutting => Kind is not (MotionKind.Rapid or MotionKind.Bridge);
    public Vector3 Direction => End - Start;
}

public sealed class NestedBarPreview
{
    private readonly TubeModel _model;
    private readonly string _partId;
    private readonly IReadOnlyDictionary<string, TubeModel> _models;

    public NestedBarPreview(TubeModel model)
    {
        _model = model;
        _partId = string.IsNullOrWhiteSpace(model.Part.Name) ? model.Part.Id.ToString() : model.Part.Name;
        _models = new Dictionary<string, TubeModel>(StringComparer.Ordinal) { [_partId] = model };
    }

    public Result<NestedBarScene> Generate(double length, int quantity, NestedBarPreviewSettings settings)
    {
        var result = PlanBars(length, quantity, settings, stockCount: 1);
        return result.IsSuccess ? BuildBar(result.Value, 0, settings) : Result<NestedBarScene>.Failure(result.Issues);
    }

    public Result<NestedBarBatch> PlanBars(double length, int quantity, NestedBarPreviewSettings settings, int stockCount)
    {
        if (!settings.HasValidSeparationLeadIn)
            return Result<NestedBarBatch>.Failure("nesting.separation-lead", NestedBarPreviewSettings.LeadInError);

        var part = _model.Part;
        var stock = new StockBar("Rohstange", part.Profile.ProfileKey, part.MaterialId, length);
        NestingResult result = BarNester.Nest(
            [new NestingPart(_partId, stock.ProfileKey, stock.MaterialId, part.LengthMm, quantity)],
            Enumerable.Range(1, stockCount).Select(index => stock with { BarId = $"Rohstange {index:D4}" }),
            settings.ToNestingSettings());
        return result.Assignments.Count == 0
            ? Result<NestedBarBatch>.Failure("nesting.preview-empty", "Kein Teil passt einschließlich Schnittspalt und Beschnitt auf die Rohstange.")
            : Result<NestedBarBatch>.Success(new(result));
    }

    public Result<NestedBarScene> BuildBar(NestedBarBatch batch, int index, NestedBarPreviewSettings settings) =>
        Build(batch.Assignments[index], settings, _models);

    public Result<NestedBarScene> Move(NestedBarScene scene, int index, double offset, NestedBarPreviewSettings settings)
    {
        if (!settings.HasValidSeparationLeadIn)
            return Result<NestedBarScene>.Failure("nesting.separation-lead", NestedBarPreviewSettings.LeadInError);

        Result<BarAssignment> moved = BarPlacementEditor.Move(scene.Plan.Assignment, index, offset, settings.ToNestingSettings());
        return moved.IsSuccess ? Build(moved.Value, settings, _models) : Result<NestedBarScene>.Failure(moved.Issues);
    }

    public static IReadOnlyList<NestedBarPreviewPlacement> GetPlacements(NestedBarScene scene) =>
        scene.Plan.Assignment.Placed.Select(part => new NestedBarPreviewPlacement(part.PartId, part.OffsetMm, part.LengthMm)).ToArray();

    public static double GetRemnant(NestedBarScene scene) => scene.Plan.Assignment.RemnantMm;

    public static IReadOnlyList<NestedBarInteriorCut> GetInteriorCuts(NestedBarScene scene, int placementIndex) =>
        placementIndex >= 0 && placementIndex < scene.Plan.Parts.Count
            ? NestedBarContourEditor.GetContours(scene, placementIndex).Where(contour => !contour.IsSeparation)
                .Select((contour, index) => new NestedBarInteriorCut(index + 1, contour.Edges[0].Start, contour.Edges.Count)).ToArray()
            : [];

    public static NestedBarScene ReorderInteriorCut(NestedBarScene scene, int placementIndex, int from, int to)
    {
        if (placementIndex < 0 || placementIndex >= scene.Plan.Parts.Count || from == to)
            return scene;

        PlacedPartMotions part = scene.Plan.Parts[placementIndex];
        var contours = NestedBarContourEditor.ReadContours(part.Motions);
        var interiors = contours.Where(contour => !contour.IsSeparation).ToList();
        if (from < 0 || to < 0 || from >= interiors.Count || to >= interiors.Count)
            return scene;

        NestedBarContour moved = interiors[from];
        interiors.RemoveAt(from);
        interiors.Insert(to, moved);
        var separation = contours.FirstOrDefault(contour => contour.IsSeparation);
        if (separation is null)
            return scene;
        int separationStart = separation.StartIndex;

        var reordered = new List<PartMotion>(part.Motions.Count);
        Vector3 position = part.Motions[0].Start;
        foreach (var interior in interiors)
        {
            AddRapid(part.Motions[interior.StartIndex].Start);
            reordered.AddRange(part.Motions.Skip(interior.StartIndex).Take(interior.EndIndex - interior.StartIndex));
            position = part.Motions[interior.EndIndex - 1].End;
        }
        AddRapid(part.Motions[separationStart].Start);
        reordered.AddRange(part.Motions.Skip(separationStart));

        var parts = scene.Plan.Parts.ToArray();
        parts[placementIndex] = part with { Motions = reordered.AsReadOnly() };
        return scene with { Plan = scene.Plan with { Parts = Array.AsReadOnly(parts) } };

        void AddRapid(Vector3 target)
        {
            if (target != position)
                reordered.Add(new PartMotion(MotionKind.Rapid, position, target));
        }
    }

    public static IReadOnlyList<NestedBarCut> GetCuts(NestedBarScene scene) =>
        OrderedContours(scene).Select((item, index) => new NestedBarCut(index + 1, item.Reference,
            item.Contour.Edges[0].Start, item.Contour.IsSeparation, item.Contour.Edges[0].Start != item.Contour.Edges[^1].End,
            scene.Plan.BevelAngles?.GetValueOrDefault(item.Reference) ?? 0)).ToArray();

    public static Result<NestedBarScene> SetBevel(NestedBarScene scene, NestedBarCutReference reference, double angle)
    {
        if (!double.IsFinite(angle) || angle is < -60 or > 60)
            return Result<NestedBarScene>.Failure("simulation.bevel-angle", "Fasenwinkel zwischen −60° und +60° eingeben.");
        var cuts = GetCuts(scene);
        if (!cuts.Any(cut => cut.Reference == reference))
            return Result<NestedBarScene>.Failure("simulation.bevel-contour", "Die gewählte Kontur ist nicht verfügbar.");
        var angles = scene.Plan.BevelAngles?.ToDictionary() ?? new Dictionary<NestedBarCutReference, double>();
        if (angle == 0)
            angles.Remove(reference);
        else
            angles[reference] = angle;
        return Result<NestedBarScene>.Success(scene with
        {
            Plan = scene.Plan with { BevelAngles = new System.Collections.ObjectModel.ReadOnlyDictionary<NestedBarCutReference, double>(angles) },
        });
    }

    public static NestedBarScene ReorderCut(NestedBarScene scene, int from, int to)
    {
        var cuts = GetCuts(scene).Select(cut => cut.Reference).ToList();
        if (from < 0 || from >= cuts.Count || to < 0 || to >= cuts.Count || from == to)
            return scene;
        NestedBarCutReference selected = cuts[from];
        cuts.RemoveAt(from);
        cuts.Insert(to, selected);
        return scene with { Plan = scene.Plan with { CutSequence = cuts.AsReadOnly() } };
    }

    private static IEnumerable<(NestedBarCutReference Reference, NestedBarContour Contour)> OrderedContours(NestedBarScene scene)
    {
        var cuts = scene.Plan.Parts.Select((part, index) => (Part: part, Index: index))
            .OrderBy(item => item.Part.Placement.OffsetMm)
            .SelectMany(item => NestedBarContourEditor.ReadContours(item.Part.Motions)
                .Select((contour, index) => (Reference: new NestedBarCutReference(item.Index, index), Contour: contour)));
        if (scene.Plan.CutSequence is not { } sequence)
            return cuts;
        var byReference = cuts.ToDictionary(item => item.Reference, item => item.Contour);
        return sequence.Select(reference => (reference, byReference[reference]));
    }

    public static IReadOnlyList<NestedBarPreviewMotion> GetMotionSegments(NestedBarScene scene)
    {
        var parts = scene.Plan.Parts;
        if (scene.Plan.CutSequence is null && scene.Plan.BevelAngles is not { Count: > 0 })
            return parts.Select((part, index) => (Part: part, Index: index))
                .OrderBy(item => item.Part.Placement.OffsetMm)
                .SelectMany(item => item.Part.Motions.Select(motion =>
                    new NestedBarPreviewMotion(motion.Start, motion.End, motion.Kind, item.Index))).ToArray();

        var motions = new List<NestedBarPreviewMotion>();
        Vector3 position = parts.MinBy(part => part.Placement.OffsetMm)!.Motions[0].Start;
        foreach (var (reference, contour) in OrderedContours(scene))
        {
            int placement = reference.PlacementIndex;
            double bevel = scene.Plan.BevelAngles?.GetValueOrDefault(reference) ?? 0;
            var source = parts[placement].Motions;
            Vector3 start = source[contour.StartIndex].Start;
            if (start != position)
                motions.Add(new(position, start, MotionKind.Rapid, placement));
            for (int i = contour.StartIndex; i < contour.EndIndex; i++)
            {
                PartMotion motion = source[i];
                motions.Add(new(motion.Start, motion.End, motion.Kind, placement)
                {
                    CompletedContour = i == contour.EndIndex - 1 ? reference : null,
                    BevelAngle = motion.Kind is MotionKind.Cut or MotionKind.Separation ? bevel : 0,
                });
            }
            position = source[contour.EndIndex - 1].End;
        }
        return motions;
    }

    internal static Result<NestedBarScene> Build(BarAssignment assignment, NestedBarPreviewSettings settings, IReadOnlyDictionary<string, TubeModel> models,
        ProfileDefinition? stockProfile = null)
    {
        if (assignment.Placed.Count == 0 || !models.TryGetValue(assignment.Placed[0].PartId, out TubeModel? first))
            return Result<NestedBarScene>.Failure("simulation.placement-empty", "Die Belegung enthält keine Bauteile.");
        double firstOffset = assignment.Placed.Min(part => part.OffsetMm);
        if (settings.SeparationLeadInMm > 0 && firstOffset > Tolerance.Linear &&
            firstOffset < settings.SeparationLeadInMm + settings.KerfMm)
            return Result<NestedBarScene>.Failure("nesting.separation-lead-start",
                "Vor dem ersten Rohr fehlt Platz für Plasma-Anschnitt und Schnittspalt.");

        var profile = stockProfile ?? first.Part.Profile;
        var issues = profile.Validate();
        if (issues.Any(issue => issue.Severity == IssueSeverity.Error))
            return Result<NestedBarScene>.Failure(issues);

        var outer = ProfileSectionBuilder.Build(profile).Outer;
        var contours = new Dictionary<string, IReadOnlyList<(IReadOnlyList<Vector3> Points, bool Closed)>>(StringComparer.Ordinal);
        var programs = new Dictionary<string, PartMotionProgram>(StringComparer.Ordinal);
        var frontContours = new Dictionary<string, IReadOnlyList<Vector3>>(StringComparer.Ordinal);
        var slopedEnds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string partId in assignment.Placed.Select(part => part.PartId).Distinct(StringComparer.Ordinal))
        {
            if (!models.TryGetValue(partId, out TubeModel? model))
                return Result<NestedBarScene>.Failure("simulation.part-geometry-missing", $"Bauteil '{partId}' wurde nicht gefunden.");
            (EndPlane start, EndPlane end) = model.ImportedBody is null
                ? EndPlane.For(model, outer)
                : (EndPlane.Perpendicular(0), EndPlane.Perpendicular(model.Part.LengthMm));
            IReadOnlyList<Vector3> firstRim = ValidEndRim(model.ImportedBody?.EndContours?.Start, model.Part.LengthMm) ?? OnPlane(start);
            IReadOnlyList<Vector3> lastRim = ValidEndRim(model.ImportedBody?.EndContours?.End, model.Part.LengthMm) ?? OnPlane(end);
            if (settings.SeparationLeadInMm > 0 && (IsSloped(firstRim) || IsSloped(lastRim)))
                return Result<NestedBarScene>.Failure("nesting.separation-lead-sloped",
                    $"Für „{model.Part.Name}“ sind Plasma-Anschnitte am Trennschnitt nur bei geraden Rohrenden verfügbar.");
            frontContours.Add(partId, firstRim);
            if (IsSloped(lastRim))
                slopedEnds.Add(partId);
            programs.Add(partId, new PartMotionProgram(partId, ClosedMotions(lastRim, MotionKind.Separation).ToArray()));
            if (model.ImportedBody is { } imported)
            {
                contours.Add(partId, (imported.InteriorContours ?? []).Where(loop => IsInterior(loop, model.Part.LengthMm))
                    .Select(loop => (loop, true)).ToArray());
            }
            else
            {
                var scene = TubeSceneBuilder.Build(model);
                if (!scene.IsSuccess)
                    return Result<NestedBarScene>.Failure(scene.Issues);
                var notches = model.Features.OfType<EndNotchFeature>().Select(feature => feature.Id).ToHashSet();
                contours.Add(partId, scene.Value.Solid.Edges
                    .Where(edge => edge.LoopIndex == 0 && (edge.Side == EdgeSide.Upper || IsThroughBody(model, edge.FeatureId)))
                    .Where(edge => edge.IsClosed ? IsInterior(edge.Points, model.Part.LengthMm) :
                        notches.Contains(edge.FeatureId) && edge.Points.Count >= 2)
                    .Select(edge => (edge.Points, edge.IsClosed))
                    .ToArray());
            }

            Vector3[] OnPlane(EndPlane plane) => outer.Vertices.Select(point =>
                new Vector3(Math.Clamp(plane.XAt(point), 0, model.Part.LengthMm), point.X, point.Y)).ToArray();
        }
        var matingReduction = MiterNesting.Create(settings, models);
        var composed = NestedBarMotionComposer.Compose(assignment, programs, SharesMiter);
        if (!composed.IsSuccess)
            return Result<NestedBarScene>.Failure(composed.Issues);

        var plan = composed.Value;
        PlacedPartMotions[] groups = plan.Parts.ToArray();
        Vector3 previousEnd = groups[0].Motions[0].Start with { X = 0 };
        double previousCutEnd = 0;
        double leadIn = settings.SeparationLeadInMm;
        bool previousRearIsSloped = false;
        PlacedPart? previousPlacement = null;
        // Connect cuts in axial order while leaving the group indices aligned with the placement list.
        foreach (int index in Enumerable.Range(0, groups.Length).OrderBy(index => groups[index].Placement.OffsetMm))
        {
            PlacedPartMotions group = groups[index];
            var motions = new List<PartMotion>();
            double front = group.Placement.OffsetMm;
            foreach (var (points, closed) in contours[group.Placement.PartId])
            {
                Vector3 offset = new(front, 0, 0);
                var path = points.Select(point => point + offset).ToArray();
                PartMotion[] cut = closed ? ClosedMotions(path, MotionKind.Cut).ToArray() :
                    path.Zip(path.Skip(1), (a, b) => new PartMotion(MotionKind.Cut, a, b)).Where(motion => motion.Start != motion.End).ToArray();
                if (cut.Length == 0)
                    continue;
                AddRapid(cut[0].Start);
                cut[0] = cut[0] with { StartsContour = true };
                motions.AddRange(cut);
                previousEnd = motions[^1].End;
            }
            IReadOnlyList<Vector3> frontRim = frontContours[group.Placement.PartId];
            if ((previousPlacement is null || !SharesMiter(previousPlacement, group.Placement)) &&
                (front - previousCutEnd > Tolerance.Linear || previousRearIsSloped || IsSloped(frontRim)))
            {
                var placedRim = frontRim.Select(point => point + new Vector3(front, 0, 0)).ToArray();
                AddSeparation(ClosedMotions(placedRim, MotionKind.Separation).ToArray(), -leadIn);
            }
            AddSeparation(group.Motions, leadIn);
            groups[index] = group with { Motions = motions.AsReadOnly() };
            previousCutEnd = front + group.Placement.LengthMm + settings.KerfMm;
            previousRearIsSloped = slopedEnds.Contains(group.Placement.PartId);
            previousPlacement = group.Placement;

            void AddRapid(Vector3 target)
            {
                if (target != previousEnd)
                    motions.Add(new PartMotion(MotionKind.Rapid, previousEnd, target));
            }

            void AddSeparation(IReadOnlyList<PartMotion> rim, double axialOffset)
            {
                if (axialOffset == 0)
                {
                    AddRapid(rim[0].Start);
                    motions.AddRange(rim);
                }
                else
                {
                    // Enter on a face and keep the original closed perimeter.
                    int seam = Enumerable.Range(0, rim.Count).MaxBy(i => (rim[i].End - rim[i].Start).Length);
                    PartMotion edge = rim[seam];
                    Vector3 entry = edge.Start + (edge.End - edge.Start) * 0.5;
                    Vector3 pierce = entry with { X = entry.X + axialOffset };
                    AddRapid(pierce);
                    motions.Add(new PartMotion(MotionKind.LeadIn, pierce, entry));
                    motions.Add(edge with { Start = entry });
                    motions.AddRange(rim.Skip(seam + 1));
                    motions.AddRange(rim.Take(seam));
                    motions.Add(edge with { End = entry });
                }
                previousEnd = motions[^1].End;
            }
        }

        return NestedBarSceneBuilder.Build(plan with { Parts = Array.AsReadOnly(groups) }, profile, models);

        bool SharesMiter(PlacedPart left, PlacedPart right)
        {
            double reduction = matingReduction?.Invoke(left.PartId, right.PartId) ?? 0;
            return reduction > 0 && Math.Abs(right.OffsetMm -
                (left.OffsetMm + left.LengthMm + settings.KerfMm - reduction)) <= Tolerance.Linear;
        }
    }

    private static bool IsSloped(IReadOnlyList<Vector3> rim) =>
        rim.Max(point => point.X) - rim.Min(point => point.X) > Tolerance.Weld;

    private static IReadOnlyList<Vector3>? ValidEndRim(IReadOnlyList<Vector3>? rim, double length) =>
        rim is { Count: >= 3 } && rim.Distinct().Take(3).Count() == 3 &&
        rim.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z) &&
            point.X >= 0 && point.X <= length) ? rim : null;

    private static bool IsInterior(IReadOnlyList<Vector3> loop, double length) =>
        loop.Count >= 3 && loop.Distinct().Take(3).Count() == 3 && loop.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y) &&
            double.IsFinite(point.Z) && point.X > Tolerance.Weld && point.X < length - Tolerance.Weld);

    private static bool IsThroughBody(TubeModel model, Guid id) =>
        model.Features.OfType<IWallCut>().Any(feature => feature.Id == id && feature.ThroughBody);

    private static IEnumerable<PartMotion> ClosedMotions(IReadOnlyList<Vector3> points, MotionKind kind) =>
        points.Select((point, index) => new PartMotion(kind, point, points[(index + 1) % points.Count]))
            .Where(motion => motion.Start != motion.End);

}
