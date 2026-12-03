namespace TubeCadCam.Application.Services;

public sealed record OrderPoolBevel(NestedBarCutReference Cut, double Angle);

public sealed record OrderPoolPreviewEdits(int BarNumber, IReadOnlyList<PlacedPartMotions> Parts,
    IReadOnlyList<NestedBarCutReference>? CutSequence, IReadOnlyList<OrderPoolBevel> Bevels)
{
    public static OrderPoolPreviewEdits Capture(int barNumber, NestedBarScene scene) =>
        new(barNumber, scene.Plan.Parts, scene.Plan.CutSequence,
            scene.Plan.BevelAngles?.Select(pair => new OrderPoolBevel(pair.Key, pair.Value)).ToArray() ?? []);

    public NestedBarScene? Restore(NestedBarScene original)
    {
        if (Parts is null || Bevels is null || Parts.Count != original.Plan.Parts.Count)
            return null;

        for (int i = 0; i < Parts.Count; i++)
        {
            if (Parts[i] is not { Motions: { Count: > 0 } motions } part ||
                part.Placement != original.Plan.Parts[i].Placement ||
                motions.Any(motion => motion is null || !Enum.IsDefined(motion.Kind)))
                return null;
        }

        var cuts = Parts.SelectMany((part, placement) => NestedBarContourEditor.ReadContours(part.Motions)
            .Select((_, contour) => new NestedBarCutReference(placement, contour))).ToHashSet();
        if (CutSequence is { } sequence && (sequence.Count != cuts.Count || !cuts.SetEquals(sequence)))
            return null;

        var bevels = new Dictionary<NestedBarCutReference, double>();
        foreach (var bevel in Bevels)
        {
            if (bevel?.Cut is not { } cut || !cuts.Contains(cut) || !double.IsFinite(bevel.Angle) ||
                bevel.Angle is < -60 or > 60 || !bevels.TryAdd(cut, bevel.Angle))
                return null;
        }

        return original with { Plan = original.Plan with { Parts = Parts, CutSequence = CutSequence, BevelAngles = bevels } };
    }
}
