using TubeCadCam.Cam;
using TubeCadCam.Domain.Common;
using TubeCadCam.Geometry;

namespace TubeCadCam.Application.Services;

public sealed record NestedBarContour(int StartIndex, int EndIndex, IReadOnlyList<PartMotion> Edges,
    PartMotion? LeadIn, PartMotion? LeadOut)
{
    public bool IsSeparation => Edges[0].Kind == MotionKind.Separation;
}

public static class NestedBarContourEditor
{
    public static IReadOnlyList<NestedBarContour> GetContours(NestedBarScene scene, int placementIndex) =>
        placementIndex >= 0 && placementIndex < scene.Plan.Parts.Count
            ? ReadContours(scene.Plan.Parts[placementIndex].Motions)
            : [];

    internal static IReadOnlyList<NestedBarContour> ReadContours(IReadOnlyList<PartMotion> motions)
    {
        var contours = new List<NestedBarContour>();
        int i = 0;
        while (i < motions.Count)
        {
            int start = i;
            PartMotion? leadIn = motions[i].Kind == MotionKind.LeadIn ? motions[i++] : null;
            if (i == motions.Count)
                break;

            MotionKind kind = motions[i].Kind;
            if (kind is not (MotionKind.Cut or MotionKind.Bridge or MotionKind.Separation))
            {
                i++;
                continue;
            }

            var edges = new List<PartMotion>();
            Vector3 entry = motions[i].Start;
            bool separation = kind == MotionKind.Separation;
            while (i < motions.Count && (separation
                       ? motions[i].Kind == MotionKind.Separation
                       : motions[i].Kind is MotionKind.Cut or MotionKind.Bridge))
            {
                if (edges.Count > 0 && motions[i].StartsContour)
                    break;
                PartMotion edge = motions[i++];
                edges.Add(edge);
                if (edge.End == entry)
                    break;
            }

            PartMotion? leadOut = i < motions.Count && motions[i].Kind == MotionKind.LeadOut ? motions[i++] : null;
            contours.Add(new(start, i, edges.AsReadOnly(), leadIn, leadOut));
        }

        return contours;
    }

    public static Result<NestedBarScene> SetSeparationEntry(NestedBarScene scene, int placementIndex,
        int contourStart, int edgeIndex, double edgeFraction, double leadOutMm)
    {
        NestedBarContour? contour = FindContour(scene, placementIndex, contourStart, edgeIndex, edgeFraction);
        if (contour is not { IsSeparation: true, LeadIn: { } oldLead })
            return Failure("Für diese Trennkontur steht kein reservierter Plasma-Anschnitt zur Verfügung.");

        double axialOffset = oldLead.Start.X - oldLead.End.X;
        if (!double.IsFinite(leadOutMm) || leadOutMm < 0 || leadOutMm > Math.Abs(axialOffset) + Tolerance.Linear)
            return Failure("Die Ausfahrt muss zwischen 0 mm und der reservierten Anschnittlänge liegen.");

        PartMotion edge = contour.Edges[edgeIndex];
        Vector3 entry = PointOnEdge(edge, edgeFraction);
        Vector3 pierce = entry with { X = entry.X + axialOffset };
        var replacement = new List<PartMotion> { new(MotionKind.LeadIn, pierce, entry) };
        if (entry != edge.End)
            replacement.Add(edge with { Start = entry });
        replacement.AddRange(contour.Edges.Skip(edgeIndex + 1));
        replacement.AddRange(contour.Edges.Take(edgeIndex));
        if (entry != edge.Start)
            replacement.Add(edge with { End = entry });

        if (leadOutMm > Tolerance.Linear)
        {
            Vector3 towardStart = edge.Start - entry;
            Vector3 towardEnd = edge.End - entry;
            Vector3 alongFace = towardEnd.Length >= towardStart.Length ? towardEnd : towardStart;
            double lateral = Math.Min(leadOutMm * 0.6, alongFace.Length);
            double axial = Math.Sqrt(leadOutMm * leadOutMm - lateral * lateral);
            Vector3 exit = entry + alongFace.Normalized() * lateral + new Vector3(Math.CopySign(axial, axialOffset), 0, 0);
            replacement.Add(new(MotionKind.LeadOut, entry, exit));
        }

        return Replace(scene, placementIndex, contour, replacement);
    }

    public static Result<NestedBarScene> SetBridge(NestedBarScene scene, int placementIndex,
        int contourStart, int edgeIndex, double edgeFraction, double widthMm)
    {
        NestedBarContour? contour = FindContour(scene, placementIndex, contourStart, edgeIndex, edgeFraction);
        if (contour is null || contour.IsSeparation)
            return Failure("Stege lassen sich auf Innenkonturen setzen.");

        var edges = contour.Edges;
        if (edges[^1].End != edges[0].Start)
            return Failure("Ein Steg benötigt eine geschlossene Innenkontur.");
        double[] lengths = edges.Select(edge => (edge.End - edge.Start).Length).ToArray();
        double perimeter = lengths.Sum();
        double existing = edges.Where(edge => edge.Kind == MotionKind.Bridge)
            .Sum(edge => (edge.End - edge.Start).Length);
        if (!double.IsFinite(widthMm) || widthMm <= Tolerance.Linear || widthMm + existing >= perimeter - Tolerance.Linear)
            return Failure("Die Stegbreite muss größer als 0 mm sein und einen Schnittabschnitt übrig lassen.");

        double center = lengths.Take(edgeIndex).Sum() + lengths[edgeIndex] * edgeFraction;
        double start = (center - widthMm / 2 + perimeter) % perimeter;
        double end = start + widthMm;
        var intervals = end > perimeter ? new[] { (0d, end - perimeter), (start, perimeter) } : new[] { (start, end) };
        var replacement = new List<PartMotion>();
        if (contour.LeadIn is { } leadIn)
            replacement.Add(leadIn);

        double offset = 0;
        for (int i = 0; i < edges.Count; i++)
        {
            PartMotion edge = edges[i];
            double length = lengths[i];
            double cursor = 0;
            foreach (var (from, to) in intervals)
            {
                double gapStart = Math.Max(0, from - offset);
                double gapEnd = Math.Min(length, to - offset);
                if (gapEnd - gapStart <= Tolerance.Linear)
                    continue;
                if (edge.Kind == MotionKind.Bridge)
                    return Failure("Der neue Steg überschneidet einen vorhandenen Steg.");
                Append(cursor, gapStart, edge.Kind);
                Append(gapStart, gapEnd, MotionKind.Bridge);
                cursor = gapEnd;
            }
            Append(cursor, length, edge.Kind);
            offset += length;

            void Append(double from, double to, MotionKind kind)
            {
                if (to > from)
                    replacement.Add(new PartMotion(kind, PointOnEdge(edge, from / length), PointOnEdge(edge, to / length))
                    {
                        StartsContour = i == 0 && from == 0 && edge.StartsContour,
                    });
            }
        }
        if (contour.LeadOut is { } leadOut)
            replacement.Add(leadOut);
        return Replace(scene, placementIndex, contour, replacement);
    }

    public static Result<NestedBarScene> RemoveBridges(NestedBarScene scene, int placementIndex, int contourStart)
    {
        var contour = GetContours(scene, placementIndex).FirstOrDefault(candidate => candidate.StartIndex == contourStart);
        if (contour is null || contour.IsSeparation || contour.Edges.All(edge => edge.Kind != MotionKind.Bridge))
            return Failure("Diese Innenkontur hat keine Stege.");
        var replacement = scene.Plan.Parts[placementIndex].Motions
            .Skip(contour.StartIndex).Take(contour.EndIndex - contour.StartIndex)
            .Select(motion => motion.Kind == MotionKind.Bridge ? motion with { Kind = MotionKind.Cut } : motion).ToArray();
        return Replace(scene, placementIndex, contour, replacement);
    }

    private static NestedBarContour? FindContour(NestedBarScene scene, int placementIndex, int contourStart,
        int edgeIndex, double edgeFraction) =>
        edgeIndex >= 0 && double.IsFinite(edgeFraction) && edgeFraction is >= 0 and <= 1
            ? GetContours(scene, placementIndex).FirstOrDefault(contour => contour.StartIndex == contourStart && edgeIndex < contour.Edges.Count)
            : null;

    private static Vector3 PointOnEdge(PartMotion edge, double fraction) => fraction switch
    {
        0 => edge.Start,
        1 => edge.End,
        _ => edge.Start + (edge.End - edge.Start) * fraction,
    };

    internal static Result<NestedBarScene> Replace(NestedBarScene scene, int placementIndex,
        NestedBarContour contour, IReadOnlyList<PartMotion> replacement)
    {
        PlacedPartMotions[] parts = scene.Plan.Parts.ToArray();
        PlacedPartMotions part = parts[placementIndex];
        int before = contour.StartIndex;
        if (before > 0 && part.Motions[before - 1].Kind == MotionKind.Rapid)
            before--;

        var updated = part.Motions.Take(before).ToList();
        Connect(updated, part.Motions[before].Start, replacement[0].Start);
        updated.AddRange(replacement);
        AppendTail(updated, part.Motions, contour.EndIndex);
        parts[placementIndex] = part with { Motions = updated.AsReadOnly() };

        if (updated[^1].End != part.Motions[^1].End)
        {
            int next = Enumerable.Range(0, parts.Length)
                .Where(i => parts[i].Placement.OffsetMm > part.Placement.OffsetMm)
                .OrderBy(i => parts[i].Placement.OffsetMm).FirstOrDefault(-1);
            if (next >= 0)
            {
                var following = new List<PartMotion>();
                IReadOnlyList<PartMotion> original = parts[next].Motions;
                if (original.Count > 0)
                {
                    int first = original[0].Kind == MotionKind.Rapid ? 1 : 0;
                    if (first < original.Count)
                    {
                        Connect(following, updated[^1].End, original[first].Start);
                        following.AddRange(original.Skip(first));
                        parts[next] = parts[next] with { Motions = following.AsReadOnly() };
                    }
                }
            }
        }

        return Result<NestedBarScene>.Success(scene with { Plan = scene.Plan with { Parts = Array.AsReadOnly(parts) } });
    }

    private static void AppendTail(List<PartMotion> target, IReadOnlyList<PartMotion> original, int index)
    {
        if (index < original.Count && original[index].Kind == MotionKind.Rapid)
            index++;
        if (index == original.Count)
            return;
        Connect(target, target[^1].End, original[index].Start);
        target.AddRange(original.Skip(index));
    }

    private static void Connect(List<PartMotion> target, Vector3 start, Vector3 end)
    {
        if (start != end)
            target.Add(new(MotionKind.Rapid, start, end));
    }

    private static Result<NestedBarScene> Failure(string message) => Result<NestedBarScene>.Failure("simulation.contour-edit", message);
}
