using TubeCadCam.Cam;
using TubeCadCam.Domain.Common;
using TubeCadCam.Geometry;
using TubeCadCam.Nesting;

namespace TubeCadCam.Application.Services;

/// <summary>The supplied motion geometry for one placement, expressed in stock coordinates.</summary>
public sealed record PlacedPartMotions(PlacedPart Placement, IReadOnlyList<PartMotion> Motions);

/// <summary>Ordered placement groups. The plan contains only motions explicitly provided for those parts.</summary>
public sealed record NestedBarMotionPlan(BarAssignment Assignment, IReadOnlyList<PlacedPartMotions> Parts);

public static class NestedBarMotionComposer
{
    private const double AxialToleranceMm = 1e-6;

    public static Result<NestedBarMotionPlan> Compose(
        BarAssignment assignment, IReadOnlyDictionary<string, PartMotionProgram> programs)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(programs);

        double stockLength = assignment.Bar.LengthMm;
        if (!double.IsFinite(stockLength) || stockLength <= 0 ||
            !double.IsFinite(assignment.RemnantMm) || assignment.RemnantMm < 0 || assignment.RemnantMm > stockLength)
            return Result<NestedBarMotionPlan>.Failure("simulation.stock-invalid", "Rohstangenlänge oder Restlänge ist ungültig.");

        PlacedPart[] placements = assignment.Placed.ToArray();
        if (placements.Length == 0)
            return Result<NestedBarMotionPlan>.Failure("simulation.placement-empty", "Die Belegung enthält keine Bauteile.");

        double previousEnd = 0;
        foreach (PlacedPart part in placements.OrderBy(part => part.OffsetMm))
        {
            double end = part.OffsetMm + part.LengthMm;
            if (string.IsNullOrWhiteSpace(part.PartId) ||
                !double.IsFinite(part.OffsetMm) || part.OffsetMm < 0 ||
                !double.IsFinite(part.LengthMm) || part.LengthMm <= 0 ||
                part.OffsetMm < previousEnd - AxialToleranceMm || end > stockLength + AxialToleranceMm)
                return Result<NestedBarMotionPlan>.Failure("simulation.placement-invalid",
                    $"Bauteil '{part.PartId}' überlappt ein anderes Bauteil, liegt außerhalb der Rohstange oder hat ungültige Maße.");
            previousEnd = end;
        }
        if (previousEnd + assignment.RemnantMm > stockLength + AxialToleranceMm)
            return Result<NestedBarMotionPlan>.Failure("simulation.stock-invalid", "Die Restlänge überschreitet das Rohstangenende.");

        var parts = new List<PlacedPartMotions>(placements.Length);
        foreach (PlacedPart part in placements)
        {
            if (!programs.TryGetValue(part.PartId, out PartMotionProgram? program) ||
                program is null || program.PartId != part.PartId || program.Motions.Count == 0)
                return Result<NestedBarMotionPlan>.Failure("simulation.part-motion-missing",
                    $"Für Bauteil '{part.PartId}' liegt kein passendes Bewegungsprogramm vor.");

            var offset = new Vector3(part.OffsetMm, 0, 0);
            var motions = new List<PartMotion>(program.Motions.Count);
            foreach (PartMotion motion in program.Motions)
            {
                Vector3 start = motion.Start + offset;
                Vector3 end = motion.End + offset;
                if (!Enum.IsDefined(motion.Kind) || !IsFinite(start) || !IsFinite(end))
                    return Result<NestedBarMotionPlan>.Failure("simulation.motion-invalid",
                        $"Das Bewegungsprogramm für Bauteil '{part.PartId}' enthält ungültige Daten.");
                if (Math.Min(start.X, end.X) < -AxialToleranceMm || Math.Max(start.X, end.X) > stockLength + AxialToleranceMm)
                    return Result<NestedBarMotionPlan>.Failure("simulation.motion-outside-bar",
                        $"Eine Bewegung für Bauteil '{part.PartId}' überschreitet axial die Rohstange.");
                motions.Add(motion with { Start = start, End = end });
            }
            parts.Add(new PlacedPartMotions(part, motions.AsReadOnly()));
        }

        return Result<NestedBarMotionPlan>.Success(new(
            assignment with { Placed = Array.AsReadOnly(placements) }, parts.AsReadOnly()));
    }

    private static bool IsFinite(Vector3 point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);
}
