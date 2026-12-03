using TubeCadCam.Cam;
using TubeCadCam.Domain.Common;
using TubeCadCam.Geometry;

namespace TubeCadCam.Application.Services;

public sealed class PreparedPartCuts(NestedBarScene original, NestedBarScene edited)
{
    public Result<NestedBarScene> Apply(NestedBarScene target)
    {
        var source = NestedBarContourEditor.GetContours(original, 0);
        var prepared = NestedBarContourEditor.GetContours(edited, 0);
        var sequence = new List<NestedBarCutReference>();
        var bevels = new Dictionary<NestedBarCutReference, double>();
        foreach (int part in Enumerable.Range(0, target.Plan.Parts.Count)
            .OrderBy(index => target.Plan.Parts[index].Placement.OffsetMm))
        {
            double dx = target.Plan.Parts[part].Placement.OffsetMm - original.Plan.Parts[0].Placement.OffsetMm;
            var offset = new Vector3(dx, 0, 0);
            var mapped = new Dictionary<int, int>();
            for (int index = 0; index < source.Count; index++)
            {
                var before = source[index];
                var after = prepared[index];
                var contours = NestedBarContourEditor.GetContours(target, part);
                int match = Enumerable.Range(0, contours.Count).FirstOrDefault(candidate =>
                    SamePath(before.Edges, contours[candidate].Edges, offset), -1);
                bool changed = !Read(before).SequenceEqual(Read(after));
                double bevel = edited.Plan.BevelAngles?.GetValueOrDefault(new(0, index)) ?? 0;
                if (match < 0)
                {
                    if (changed || bevel != 0 || edited.Plan.CutSequence is not null)
                        return Result<NestedBarScene>.Failure("nesting.preparation-mismatch",
                            "Eine vorbereitete Kontur passt nicht zur Belegung. Anschnitt und Beschnitt prüfen.");
                    continue;
                }

                mapped.Add(index, match);
                if (changed)
                {
                    var targetContour = contours[match];
                    if (before.IsSeparation && !SamePath(Read(before), Read(targetContour), offset))
                        return Result<NestedBarScene>.Failure("nesting.preparation-lead",
                            "Der vorbereitete Anschnitt benötigt dieselbe Anschnittlänge wie am Einzelteil.");
                    var motions = Read(after).Select(motion => motion with
                    {
                        Start = motion.Start + offset, End = motion.End + offset,
                    }).ToArray();
                    target = NestedBarContourEditor.Replace(target, part, targetContour, motions).Value;
                }
                if (bevel != 0)
                    bevels.Add(new(part, match), bevel);
            }

            if (edited.Plan.CutSequence is { } order)
            {
                var remaining = NestedBarContourEditor.GetContours(target, part);
                var unmatched = Enumerable.Range(0, remaining.Count).Except(mapped.Values);
                sequence.AddRange(unmatched.Select(index => new NestedBarCutReference(part, index)));
                sequence.AddRange(order.Select(cut => new NestedBarCutReference(part, mapped[cut.ContourIndex])));
            }
        }

        return Result<NestedBarScene>.Success(target with
        {
            Plan = target.Plan with
            {
                BevelAngles = bevels,
                CutSequence = edited.Plan.CutSequence is null ? null : sequence,
            },
        });
    }

    private static bool SamePath(IEnumerable<PartMotion> source, IEnumerable<PartMotion> target, Vector3 offset) =>
        source.SequenceEqual(target.Select(motion => motion with
        {
            Start = motion.Start - offset, End = motion.End - offset,
        }), MotionGeometryComparer.Instance);

    private static IEnumerable<PartMotion> Read(NestedBarContour contour)
    {
        if (contour.LeadIn is { } leadIn)
            yield return leadIn;
        foreach (var edge in contour.Edges)
            yield return edge;
        if (contour.LeadOut is { } leadOut)
            yield return leadOut;
    }

    private sealed class MotionGeometryComparer : IEqualityComparer<PartMotion>
    {
        public static MotionGeometryComparer Instance { get; } = new();
        public bool Equals(PartMotion? left, PartMotion? right) => left is not null && right is not null &&
            left.Kind == right.Kind && (left.Start - right.Start).Length < Tolerance.Weld &&
            (left.End - right.End).Length < Tolerance.Weld;
        public int GetHashCode(PartMotion motion) => motion.Kind.GetHashCode();
    }
}
