using TubeCadCam.Cad;
using TubeCadCam.Geometry;

namespace TubeCadCam.Application.Services;

internal static class MiterNesting
{
    internal static Func<string, string, double>? Create(NestedBarPreviewSettings settings,
        IReadOnlyDictionary<string, TubeModel> models)
    {
        if (!settings.ShareMatchingMiters || settings.SeparationLeadInMm != 0)
            return null;

        var ends = models.Where(pair => pair.Value.ImportedBody is null &&
                pair.Value.Features.OfType<EndMiterFeature>().Any() &&
                !pair.Value.Features.Any(feature => feature is EndNotchFeature or SlitFeature))
            .ToDictionary(pair => pair.Key, pair =>
                EndPlane.For(pair.Value, ProfileSectionBuilder.Build(pair.Value.Part.Profile).Outer));

        return (left, right) =>
        {
            if (!ends.TryGetValue(left, out var first) || !ends.TryGetValue(right, out var second) ||
                !Equals(models[left].Part.Profile, models[right].Part.Profile) ||
                (first.End.Gradient - second.Start.Gradient).Length > Tolerance.Linear)
                return 0;

            double leftLength = models[left].Part.LengthMm;
            double rightLength = models[right].Part.LengthMm;
            double axialKerf = settings.KerfMm * Math.Sqrt(1 + first.End.Gradient.Dot(first.End.Gradient));
            double reduction = leftLength - first.End.X0 + second.Start.X0 - (axialKerf - settings.KerfMm);
            return reduction > Tolerance.Weld && reduction < Math.Min(leftLength, rightLength) ? reduction : 0;
        };
    }
}
