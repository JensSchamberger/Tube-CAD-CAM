using TubeCadCam.Domain.Common;

namespace TubeCadCam.Nesting;

public static class BarPlacementEditor
{
    private const double AxialToleranceMm = 1e-6;

    /// <summary>
    /// Moves a single placement by its list index without changing the supplied order.
    /// Use the kerf and trim settings of the original assignment.
    /// </summary>
    public static Result<BarAssignment> Move(
        BarAssignment assignment, int placementIndex, double offsetMm, NestingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(settings);

        if (placementIndex < 0 || placementIndex >= assignment.Placed.Count)
            return Result<BarAssignment>.Failure("nesting.placement-index", "Die ausgewählte Teileinstanz ist nicht auf dieser Rohstange vorhanden.");
        if (!double.IsFinite(offsetMm))
            return Result<BarAssignment>.Failure("nesting.placement-offset", "Die Teileposition muss eine endliche Millimeterangabe sein.");
        if (!IsNonNegativeFinite(settings.KerfMm) || !IsNonNegativeFinite(settings.StartTrimMm) ||
            !IsNonNegativeFinite(settings.EndTrimMm) || !IsNonNegativeFinite(settings.InterPartClearanceMm))
            return Result<BarAssignment>.Failure("nesting.placement-settings", "Schnittspalt und Beschnitte müssen endlich und nicht negativ sein.");

        double stockLength = assignment.Bar.LengthMm;
        double usableEnd = stockLength - settings.EndTrimMm;
        if (!double.IsFinite(stockLength) || stockLength <= 0 || usableEnd < settings.StartTrimMm)
            return Result<BarAssignment>.Failure("nesting.placement-stock", "Rohstangenlänge und Beschnitte ergeben keinen gültigen Nutzbereich.");

        PlacedPart[] placements = assignment.Placed.ToArray();
        placements[placementIndex] = placements[placementIndex] with { OffsetMm = offsetMm };

        double tailStart = settings.StartTrimMm;
        double clearance = 0;
        foreach (PlacedPart part in placements.OrderBy(part => part.OffsetMm))
        {
            double occupiedEnd = part.OffsetMm + (part.LengthMm + settings.KerfMm);
            if (string.IsNullOrWhiteSpace(part.PartId) || !double.IsFinite(part.OffsetMm) ||
                !double.IsFinite(part.LengthMm) || part.LengthMm <= 0 ||
                part.OffsetMm < settings.StartTrimMm || occupiedEnd > usableEnd + AxialToleranceMm)
                return Result<BarAssignment>.Failure("nesting.placement-outside-usable-stock",
                    $"Für Bauteil „{part.PartId}“ liegt kein gültiger Abschnitt einschließlich Schnittspalt im nutzbaren Stangenbereich.");
            if (part.OffsetMm < tailStart + clearance - AxialToleranceMm)
                return Result<BarAssignment>.Failure("nesting.placement-conflict",
                    $"Bauteil „{part.PartId}“ überschneidet ein anderes Bauteil oder dessen Schnittspalt.");

            tailStart = Math.Max(tailStart, occupiedEnd);
            clearance = settings.InterPartClearanceMm;
        }

        return Result<BarAssignment>.Success(assignment with
        {
            Placed = Array.AsReadOnly(placements),
            RemnantMm = Math.Max(0, usableEnd - tailStart),
        });
    }

    private static bool IsNonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
