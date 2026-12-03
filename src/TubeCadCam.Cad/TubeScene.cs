using TubeCadCam.Domain;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Geometry;

namespace TubeCadCam.Cad;

/// <summary>
/// Cutter volume of one feature for the optional transparent feature preview. It is only a visualisation aid:
/// the real openings are part of <see cref="TubeScene.Body"/>, and a preview shape is no proof that the feature was applied.
/// </summary>
public sealed record FeatureShape(Guid FeatureId, TriangleMesh Mesh);

/// <param name="Body">The real, machined body (openings subtracted).</param>
/// <param name="Solid">The body with face provenance, cut edges and the list of features that could not be applied.</param>
/// <param name="PreviewShapes">Cutter volumes for the transparent feature preview (also for features that failed).</param>
/// <param name="SkippedFeatures">Features without any geometry (invalid parameters or angle missing the profile).</param>
public sealed record TubeScene(
    ProfileSection Section,
    TriangleMesh Body,
    TubeSolid Solid,
    IReadOnlyList<FeatureShape> PreviewShapes,
    IReadOnlyList<Guid> SkippedFeatures,
    Bounds3 Bounds)
{
    /// <summary>Features that are NOT part of the body because the subtraction could not be computed safely.</summary>
    public IReadOnlyList<FeatureFailure> Failures => Solid.Failures;

    /// <summary>Verified closed lateral openings of a STEP body in tube coordinates.</summary>
    public IReadOnlyList<IReadOnlyList<Vector3>>? InteriorContours { get; init; }
    public TubeEndContours? EndContours { get; init; }
}

/// <summary>Creates the display geometry of a tube model. Pure CAD: no CAM or machine data involved.</summary>
public static class TubeSceneBuilder
{
    public static Result<TubeScene> Build(TubeModel model)
    {
        IReadOnlyList<ValidationIssue> partIssues = model.Part.Validate();
        if (partIssues.Any(i => i.Severity == IssueSeverity.Error))
        {
            return Result<TubeScene>.Failure(partIssues);
        }

        if (model.ImportedBody is { } imported)
        {
            TriangleMesh mesh = imported.Mesh;
            var failures = model.Features.Select(f => new FeatureFailure(f.Id, "step.edit-unsupported", "Zusätzliche Bearbeitungen am STEP-Körper benötigen die B-Rep-Bearbeitung.")).ToArray();
            var importedSolid = new TubeSolid(mesh, Enumerable.Repeat(new FaceTag(SolidFaceKind.OuterSurface, 0, null, null), mesh.TriangleCount).ToArray(), [], [], failures, MeshTopology.Analyze(mesh));
            return Result<TubeScene>.Success(new TubeScene(new ProfileSection(imported.Section.Outer, imported.Section.Voids), mesh, importedSolid, [], [], mesh.Bounds)
            {
                InteriorContours = imported.InteriorContours,
                EndContours = imported.EndContours,
            });
        }
        ProfileDefinition profile = model.Part.Profile;
        ProfileSection section = ProfileSectionBuilder.Build(profile);
        var surface = new SectionSurface(section.Outer);
        double length = model.Part.LengthMm;
        TubeSolid solid;
        try
        {
            solid = TubeSolidBuilder.Build(model, section);
        }
        catch (InvalidOperationException ex)
        {
            return Result<TubeScene>.Failure("solid.body-failed", ex.Message);
        }

        TriangleMesh body = solid.Mesh;

        var shapes = new List<FeatureShape>();
        var skipped = new List<Guid>();
        Bounds2 sb = section.Outer.Bounds;
        double reach = Math.Sqrt((sb.Width * sb.Width) + (sb.Height * sb.Height));

        foreach (TubeFeature f in model.Features)
        {
            if (f.ValidateParameters().Any(i => i.Severity == IssueSeverity.Error))
            {
                skipped.Add(f.Id);
                continue;
            }

            switch (f)
            {
                case IWallCut cut:
                    FeatureShape? shape = BuildWallPreview(model.Part, surface, cut, f, reach);
                    if (shape is null)
                    {
                        skipped.Add(f.Id);
                        break;
                    }

                    shapes.Add(shape);
                    break;

                case SlitFeature slit:
                    Vector2 d = TubeCoordinateSystem.Direction(slit.AngleDeg);
                    Vector2 perp = new(-d.Y, d.X);
                    double half = reach * 0.75;
                    var rect = new Polygon2([
                        (d * -half) + (perp * (-slit.WidthMm / 2)), (d * half) + (perp * (-slit.WidthMm / 2)),
                        (d * half) + (perp * (slit.WidthMm / 2)), (d * -half) + (perp * (slit.WidthMm / 2)),
                    ]);
                    (double x0, double x1) = slit.End == TubeEnd.Start ? (-1.0, slit.DepthMm) : (length - slit.DepthMm, length + 1.0);
                    shapes.Add(new FeatureShape(f.Id, PrismBuilder.Build(rect, (q, x) => new Vector3(x, q.X, q.Y), x0, x1)));
                    break;

                case EndMiterFeature:
                    break; // part of the body geometry

                default:
                    skipped.Add(f.Id);
                    break;
            }
        }

        return Result<TubeScene>.Success(new TubeScene(section, body, solid, shapes, skipped, body.Bounds));
    }

    public static FeatureShape? BuildWallPreview(TubePart part, ProfileSection section, TubeFeature feature)
    {
        if (feature is not IWallCut cut || feature.ValidateParameters().Any(issue => issue.Severity == IssueSeverity.Error))
            return null;
        Bounds2 bounds = section.Outer.Bounds;
        double reach = Math.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height);
        return BuildWallPreview(part, new SectionSurface(section.Outer), cut, feature, reach);
    }

    private static FeatureShape? BuildWallPreview(TubePart part, SectionSurface surface, IWallCut cut, TubeFeature feature, double reach)
    {
        if (surface.Locate(cut.AngleDeg, feature.FacePlacement) is not { } hit)
            return null;
        double wall = Math.Max(part.Profile.NominalWallThicknessMm, 0.1);
        double center = cut.AxialCenter(part.LengthMm);
        Vector3 Map(Vector2 uv, double h) => new(center + uv.X,
            hit.Position.X + hit.Tangent.X * uv.Y + hit.Normal.X * h,
            hit.Position.Y + hit.Tangent.Y * uv.Y + hit.Normal.Y * h);
        return new FeatureShape(feature.Id, PrismBuilder.Build(cut.Outline(48, 8), Map,
            cut.ThroughBody ? -reach : -1.5 * wall, 0.5 * wall));
    }
}
