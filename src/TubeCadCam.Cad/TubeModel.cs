using System.Text.Json.Serialization;
using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;

namespace TubeCadCam.Cad;

/// <summary>Editable CAD model of one tube part: the part definition plus its machining features.</summary>
public sealed record TubeModel(TubePart Part, IReadOnlyList<TubeFeature> Features)
{
    public ImportedStepBody? ImportedBody { get; init; }
    public Guid Id => Part.Id;

    public TubeModel AddFeature(TubeFeature feature) => this with { Features = [.. Features, feature] };

    /// <summary>Replaces the feature with the same id (keeps its position in the list).</summary>
    public TubeModel ReplaceFeature(TubeFeature feature) =>
        this with { Features = Features.Select(f => f.Id == feature.Id ? feature : f).ToArray() };

    public TubeModel RemoveFeature(Guid featureId) => this with { Features = Features.Where(f => f.Id != featureId).ToArray() };

    public IReadOnlyList<ValidationIssue> Validate()
    {
        var issues = TubeModelValidator.Validate(this).ToList();
        if (ImportedBody is { } imported && Math.Abs(Part.LengthMm - imported.LengthMm) > 1e-6)
            issues.Add(new ValidationIssue("step.length-locked", "Die Länge des importierten Körpers kann erst mit B-Rep-Bearbeitung geändert werden."));
        if (ImportedBody is { } body)
        {
            var expected = new[] { body.Section.Outer }.Concat(body.Section.Voids).ToArray();
            var actual = Part.Profile is TubeCadCam.Domain.Profiles.CustomProfile custom
                ? new[] { custom.Outer }.Concat(custom.Voids).ToArray() : [];
            bool same = actual.Length == expected.Length && actual.Zip(expected).All(pair =>
                pair.First.Vertices.Count == pair.Second.Vertices.Count &&
                pair.First.Vertices.Zip(pair.Second.Vertices).All(points => (points.First - points.Second).Length <= 0.001));
            if (!same)
                issues.Add(new ValidationIssue("step.profile-locked", "Das Profil des importierten Körpers kann erst mit B-Rep-Bearbeitung geändert werden."));
        }
        return issues;
    }
}

public sealed record ImportedStepBody(TubeCadCam.Geometry.TriangleMesh Mesh, double VolumeMm3, double LengthMm, TubeCadCam.Domain.Profiles.CustomProfile Section, string StepSource)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StepCoordinateTransform? CoordinateTransform { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IReadOnlyList<TubeCadCam.Geometry.Vector3>>? InteriorContours { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TubeEndContours? EndContours { get; init; }
}

public sealed record TubeEndContours(IReadOnlyList<TubeCadCam.Geometry.Vector3>? Start,
    IReadOnlyList<TubeCadCam.Geometry.Vector3>? End);
