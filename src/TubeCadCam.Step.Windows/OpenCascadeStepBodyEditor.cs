using Occt;
using TubeCadCam.Cad;
using TubeCadCam.Domain.Common;
using TubeCadCam.Geometry;
using Vector3 = TubeCadCam.Geometry.Vector3;

namespace TubeCadCam.Step.Windows;

public sealed partial class OpenCascadeStepImporter
{
    public Result<TubeScene> BuildEditedScene(TubeModel model)
    {
        IReadOnlyList<ValidationIssue> issues = model.Part.Validate();
        if (issues.Any(issue => issue.Severity == IssueSeverity.Error))
            return Result<TubeScene>.Failure(issues);
        if (model.ImportedBody is not { } imported || model.Features.Count == 0)
            return TubeSceneBuilder.Build(model);

        if (imported.CoordinateTransform is not { IsAxisConfirmed: true } transform || string.IsNullOrWhiteSpace(imported.StepSource))
            return FailureScene(model, "step.edit-frame", "Für die STEP-Bearbeitung sind die Originaldaten und eine bestätigte Rohrachse erforderlich. Bitte STEP neu importieren.");

        string path = Path.Combine(Path.GetTempPath(), "tubecad-edit-" + Guid.NewGuid().ToString("N") + ".step");
        Gate.Wait();
        try
        {
            File.WriteAllText(path, imported.StepSource);
            using var reader = new STEPControl_Reader();
            if (reader.ReadFile(path) != IFSelect_ReturnStatus.IFSelect_RetDone || reader.TransferRoots() == 0)
                return FailureScene(model, "step.edit-read", "Die ursprüngliche STEP-Geometrie konnte für die Bearbeitung nicht gelesen werden.");
            using var source = reader.OneShape();
            TopoDS_Shape body = GetEditableBody(source);
            try
            {
                TriangleMesh mesh = imported.Mesh;
                MeshTopologyReport topology = MeshTopology.Analyze(mesh);
                double volume = Volume(body);
                var applied = new List<Guid>();
                var failures = new List<FeatureFailure>();
                foreach (TubeFeature feature in model.Features)
                {
                    if (feature is not (HoleFeature or SlotFeature or EndMiterFeature or TubePenetrationFeature))
                    {
                        failures.Add(new FeatureFailure(feature.Id, "step.edit-feature", "Diese Bearbeitung ist am STEP-Körper nicht verfügbar."));
                        continue;
                    }

                    TopoDS_Shape? edited = null;
                    try
                    {
                        ValidationIssue? issue = feature.ValidateParameters().FirstOrDefault(problem => problem.Severity == IssueSeverity.Error);
                        if (issue is not null)
                            throw new InvalidOperationException(issue.Message);

                        edited = feature switch
                        {
                            EndMiterFeature miter => CutMiter(body, imported, transform, miter, volume),
                            TubePenetrationFeature insertion => CutInsertion(body, imported, transform, insertion, volume),
                            _ => CutWall(body, imported, transform, (IWallCut)feature, volume),
                        };
                        TriangleMesh candidateMesh = ToTubeMesh(Mesh(edited, null, CancellationToken.None), transform);
                        MeshTopologyReport candidateTopology = MeshTopology.Analyze(candidateMesh);
                        if (!candidateTopology.IsValidSolid)
                            throw new InvalidOperationException("Der Schnitt ergibt kein geschlossenes, orientiertes Netz.");

                        volume = Volume(edited);
                        body.Dispose();
                        body = edited;
                        edited = null;
                        mesh = candidateMesh;
                        topology = candidateTopology;
                        applied.Add(feature.Id);
                    }
                    catch (Exception ex)
                    {
                        string code = feature switch
                        {
                            HoleFeature => "step.edit-hole",
                            SlotFeature => "step.edit-slot",
                            TubePenetrationFeature => "step.edit-insertion",
                            _ => "step.edit-miter",
                        };
                        failures.Add(new FeatureFailure(feature.Id, code, ex.Message));
                    }
                    finally { edited?.Dispose(); }
                }

                var scene = CreateEditedScene(imported, mesh, topology, applied, failures);
                return applied.Count == 0 ? scene : Result<TubeScene>.Success(scene.Value with
                {
                    InteriorContours = StepInteriorContours.Read(body, transform, imported.Section, imported.LengthMm),
                    EndContours = StepEndContours.Read(body, transform, imported.Section, imported.LengthMm),
                });
            }
            finally { body.Dispose(); }
        }
        catch (Exception ex)
        {
            return FailureScene(model, "step.edit-failed", "Die STEP-Bearbeitung konnte nicht geladen werden: " + ex.Message);
        }
        finally
        {
            try { File.Delete(path); }
            finally { Gate.Release(); }
        }
    }

    private static TopoDS_Shape GetEditableBody(TopoDS_Shape source)
    {
        using var solids = new TopExp_Explorer(source, TopAbs_ShapeEnum.TopAbs_SOLID);
        if (solids.More)
        {
            TopoDS_Shape body = solids.Current;
            solids.Next();
            if (!solids.More)
                return body;
            body.Dispose();
            throw new InvalidOperationException("Die STEP-Bearbeitung benötigt genau einen Volumenkörper.");
        }

        // An importer-compatible sewn shell is an editable body only if it closes as one valid solid.
        using var sewing = new BRepBuilderAPI_Sewing(0.01);
        sewing.Add(source);
        sewing.Perform();
        using var sewn = sewing.SewedShape;
        using var shells = new TopExp_Explorer(sewn, TopAbs_ShapeEnum.TopAbs_SHELL);
        if (!shells.More)
            throw new InvalidOperationException("Aus den STEP-Flächen konnte keine geschlossene Hülle gebildet werden.");
        using var first = shells.Current;
        shells.Next();
        if (shells.More)
            throw new InvalidOperationException("Die STEP-Bearbeitung benötigt eine zusammenhängende Hülle.");
        using var shell = new TopoDS_Shell { TShape = first.TShape, Location = first.Location, Orientation = first.Orientation };
        using var builder = new BRepBuilderAPI_MakeSolid(shell);
        var solid = builder.Solid;
        if (Volume(solid) < 0)
            solid.Reverse();
        using var analyzer = new BRepCheck_Analyzer(solid);
        if (analyzer.IsValid() && Volume(solid) > 0)
            return solid;
        solid.Dispose();
        throw new InvalidOperationException("Die genähte STEP-Hülle bildet keinen gültigen Volumenkörper.");
    }

    private static TopoDS_Shape CutWall(TopoDS_Shape body, ImportedStepBody imported,
        StepCoordinateTransform transform, IWallCut feature, double originalVolume)
    {
        if (!double.IsFinite(feature.AngleDeg) || feature.AngleDeg is < 0 or >= 360 ||
            feature is SlotFeature slot && !double.IsFinite(slot.RotationDeg))
            throw new InvalidOperationException("Der Winkel der STEP-Wandbearbeitung ist ungültig.");

        double axialCenter = feature.AxialCenter(imported.LengthMm);
        var section = new SectionSurface(imported.Section.Outer);
        SurfacePoint? face = feature is TubeFeature { FacePlacement: { } placement }
            ? section.LocateFace(placement) ?? throw new InvalidOperationException("Die gewählte STEP-Profilfläche ist ungültig.")
            : null;
        Vector2 radial = face?.Normal ?? TubeCoordinateSystem.Direction(feature.AngleDeg);
        Vector3 direction = new(0, -radial.X, -radial.Y);
        double rotation = feature is SlotFeature rotated ? rotated.RotationDeg * (Math.PI / 180) : 0;
        Vector3 major = new(Math.Cos(rotation), -radial.Y * Math.Sin(rotation), radial.X * Math.Sin(rotation));
        double radius = feature is HoleFeature hole ? hole.DiameterMm / 2 : ((SlotFeature)feature).WidthMm / 2;
        double straightHalf = feature is SlotFeature extended ? (extended.LengthMm - extended.WidthMm) / 2 : 0;
        double axialHalf = radius + (straightHalf * Math.Abs(major.X));
        if (!double.IsFinite(axialCenter) || axialCenter - axialHalf <= Tolerance.Linear ||
            axialCenter + axialHalf >= imported.LengthMm - Tolerance.Linear)
            throw new InvalidOperationException("Die STEP-Wandbearbeitung muss vollständig zwischen den Rohrenden liegen.");

        Bounds3 bounds = imported.Mesh.Bounds;
        double outside = Math.Abs(radial.X) * Math.Max(Math.Abs(bounds.Min.Y), Math.Abs(bounds.Max.Y)) +
                         Math.Abs(radial.Y) * Math.Max(Math.Abs(bounds.Min.Z), Math.Abs(bounds.Max.Z)) + 1;
        Vector2 entry = face?.Position ?? Vector2.Zero;
        var endpoint = new Vector3(axialCenter, entry.X, entry.Y);
        double entryHeight = entry.Dot(radial);
        Vector3 sourceDirection = transform.ToSourceDirection(direction);
        Vector3 sourceMajor = transform.ToSourceDirection(major);
        using var axisDirection = new gp_Dir(sourceDirection.X, sourceDirection.Y, sourceDirection.Z);

        TopoDS_Shape MakeTool(double offset, double depth) => MakeWallTool(
            transform.ToSourcePoint(endpoint - direction * offset), axisDirection, sourceDirection, sourceMajor, radius, straightHalf, depth);

        if (feature.ThroughBody)
        {
            using var full = MakeTool(outside - entryHeight, 2 * outside);
            return CutBody(body, full, originalVolume);
        }

        if (face is { } explicitFace)
        {
            double? depth = section.MaterialDepth(explicitFace);
            double flangeDepth = double.PositiveInfinity;
            if (section.TopFlangeBounds() is { } flange)
            {
                double width = flange.Right - flange.Left;
                foreach (double fraction in new[] { 0.25, 0.75 })
                    if (section.TopFlangeAt(width * fraction) is { } probe && section.LocateFace(probe) is { } sample &&
                        section.MaterialDepth(sample) is { } sampleDepth)
                        flangeDepth = Math.Min(flangeDepth, sampleDepth);
            }
            if (depth is null || depth.Value > flangeDepth + 0.075 || new[] { -radius, -radius / 2, radius / 2, radius }.Any(offset =>
                    section.MaterialDepth(explicitFace with { Position = entry + explicitFace.Tangent * offset }) is not { } adjacent ||
                    Math.Abs(adjacent - depth.Value) > 0.075))
                throw new InvalidOperationException("Die Bohrung überschneidet eine Flanschkante oder den Übergang zum Steg.");
            string? failure = CheckDepth(outside - entryHeight, outside - entryHeight + depth.Value + 0.2, out TopoDS_Shape? drilled);
            return drilled ?? throw new InvalidOperationException(failure);
        }

        string? firstFailure = CheckDepth(outside, outside, out TopoDS_Shape? edited);
        if (edited is not null)
            return edited;

        // A midpoint section without an inner contour can have material at X's transverse origin
        // (for example an H or T web). Try free-space stops on either side of that origin.
        bool centeredWebHole = feature is HoleFeature && imported.Section.Voids.Count == 0 &&
            new SectionSurface(imported.Section.Outer).CenteredWebAngle() is { } webAngle &&
            Math.Abs(Math.IEEERemainder(feature.AngleDeg - webAngle, 180)) < 1e-6;
        if ((feature is SlotFeature && imported.Section.Voids.Count == 0) || centeredWebHole)
        {
            foreach (double fraction in new[] { 0.75, 0.5, 0.25, 1.25, 1.5, 1.75, 2.0 })
            {
                CheckDepth(outside, outside * fraction, out edited);
                if (edited is not null)
                    return edited;
            }
        }
        throw new InvalidOperationException(firstFailure);

        string? CheckDepth(double startOffset, double depth, out TopoDS_Shape? result)
        {
            result = null;
            const double capClearance = 0.05;
            using var clearanceTool = MakeTool(startOffset - depth + capClearance, 2 * capClearance);
            using var intersection = new BRepAlgoAPI_Common(body, clearanceTool);
            if (!intersection.IsDone)
                throw new InvalidOperationException("Der Innenabstand der STEP-Wandbearbeitung konnte nicht geprüft werden.");
            using var common = intersection.Shape;
            if (Volume(common) > 1e-7)
                return "Der Schnittweg endet in Material. Die Wandbearbeitung würde mehr als eine freie Rohrwand betreffen.";

            using var cutter = MakeTool(startOffset, depth);
            using var removedMaterial = new BRepAlgoAPI_Common(body, cutter);
            if (!removedMaterial.IsDone)
                throw new InvalidOperationException("Der Materialeingriff der STEP-Wandbearbeitung konnte nicht geprüft werden.");
            using var removedShape = removedMaterial.Shape;
            using var removedSolids = new TopExp_Explorer(removedShape, TopAbs_ShapeEnum.TopAbs_SOLID);
            if (!removedSolids.More)
                return "Die STEP-Wandbearbeitung entfernt kein Material.";
            removedSolids.Next();
            if (removedSolids.More)
                return "Der Schnittweg trifft mehrere getrennte Materialbereiche.";

            result = CutBody(body, cutter, originalVolume);
            return null;
        }
    }

    private static TopoDS_Shape CutInsertion(TopoDS_Shape body, ImportedStepBody imported,
        StepCoordinateTransform transform, TubePenetrationFeature feature, double originalVolume)
    {
        Vector2 radial = TubeCoordinateSystem.Direction(feature.AngleDeg);
        SurfacePoint surface = new SectionSurface(imported.Section.Outer).Locate(feature.AngleDeg)
            ?? throw new InvalidOperationException("Der Umfangswinkel trifft das Rohrprofil nicht.");
        double angle = feature.InsertionTiltDeg * Math.PI / 180;
        double cosine = Math.Cos(angle);
        double sine = Math.Sin(angle);
        double radius = feature.OutsideDiameterMm / 2;
        Vector3 direction = new(sine, -radial.X * cosine, -radial.Y * cosine);
        Vector3 entry = new(feature.AxialPositionMm, surface.Position.X, surface.Position.Y);
        double entryProjection = surface.Position.Dot(radial);
        double minimum = double.PositiveInfinity;
        double maximum = double.NegativeInfinity;
        foreach (Vector3 point in imported.Mesh.Positions)
        {
            double projection = radial.Dot(new Vector2(point.Y, point.Z));
            minimum = Math.Min(minimum, projection);
            maximum = Math.Max(maximum, projection);
        }

        double from = (entryProjection - maximum - radius - 1) / cosine;
        double to = (entryProjection - minimum + radius + 1) / cosine;
        double referenceEnd = feature.ThroughBody ? (entryProjection - minimum) / cosine : entryProjection / cosine;
        double referenceStart = (entryProjection - maximum) / cosine;
        double axialStart = entry.X + referenceStart * sine;
        double axialEnd = entry.X + referenceEnd * sine;
        double axialMargin = radius / cosine + Tolerance.Linear;
        if (Math.Min(axialStart, axialEnd) - axialMargin <= 0 ||
            Math.Max(axialStart, axialEnd) + axialMargin >= imported.LengthMm)
            throw new InvalidOperationException("Die Rohrdurchführung muss vollständig zwischen den Rohrenden liegen.");

        Vector3 sourceDirection = transform.ToSourceDirection(direction);
        using var axis = new gp_Dir(sourceDirection.X, sourceDirection.Y, sourceDirection.Z);
        TopoDS_Shape Cylinder(double start, double end) =>
            MakeCylinder(transform.ToSourcePoint(entry + direction * start), axis, radius, end - start);

        if (feature.ThroughBody)
        {
            using var full = Cylinder(from, to);
            return CutBody(body, full, originalVolume);
        }

        // Seek a free cap before or at the transverse origin and accept exactly one connected wall.
        for (int step = 0; step <= 12; step++)
        {
            double end = referenceEnd * (1 - step / 12.0);
            const double clearance = 0.05;
            using var cap = Cylinder(end - clearance, end + clearance);
            using var capCheck = new BRepAlgoAPI_Common(body, cap);
            if (!capCheck.IsDone)
                continue;
            using var capHit = capCheck.Shape;
            if (Volume(capHit) > 1e-7)
                continue;
            using var wall = Cylinder(from, end);
            using var contact = new BRepAlgoAPI_Common(body, wall);
            if (!contact.IsDone)
                continue;
            using var material = contact.Shape;
            using var solids = new TopExp_Explorer(material, TopAbs_ShapeEnum.TopAbs_SOLID);
            if (!solids.More)
                continue;
            solids.Next();
            if (!solids.More)
                return CutBody(body, wall, originalVolume);
        }
        throw new InvalidOperationException("Für diese Rohrdurchführung wurde kein freies Ende hinter genau einer Wand gefunden.");
    }

    private static TopoDS_Shape CutMiter(TopoDS_Shape body, ImportedStepBody imported,
        StepCoordinateTransform transform, EndMiterFeature feature, double originalVolume)
    {
        if (!Enum.IsDefined(feature.End))
            throw new InvalidOperationException("Das Rohrende für den schrägen Schnitt ist ungültig.");

        EndPlane plane = EndPlane.ForMiter(feature, imported.Section.Outer, imported.LengthMm);
        Vector3 planeNormal = new Vector3(1, -plane.Gradient.X, -plane.Gradient.Y).Normalized();
        Vector3 removeDirection = feature.End == TubeEnd.Start ? planeNormal * -1 : planeNormal;
        Vector2 tiltAxis = TubeCoordinateSystem.Direction(feature.TiltAxisAngleDeg);
        var alongPlane = new Vector3(0, tiltAxis.X, tiltAxis.Y);
        Vector3 acrossPlane = removeDirection.Cross(alongPlane);
        var planePoint = new Vector3(plane.X0, 0, 0);
        Bounds3 bounds = imported.Mesh.Bounds;
        // The box realizes the removed half-space over the complete bounds of the imported part.
        double reach = (bounds.Center - planePoint).Length + bounds.Radius + 1;
        Vector3 corner = planePoint - (alongPlane * reach) - (acrossPlane * reach);
        using var cutter = MakeBox(transform.ToSourcePoint(corner), transform.ToSourceDirection(removeDirection),
            transform.ToSourceDirection(alongPlane), 2 * reach, 2 * reach, reach);
        return CutBody(body, cutter, originalVolume);
    }

    private static TopoDS_Shape CutBody(TopoDS_Shape body, TopoDS_Shape cutter, double originalVolume)
    {
        using var cut = new BRepAlgoAPI_Cut(body, cutter);
        if (!cut.IsDone)
            throw new InvalidOperationException("OpenCascade konnte den STEP-Schnitt nicht anwenden.");

        TopoDS_Shape result = cut.Shape;
        try
        {
            using var solids = new TopExp_Explorer(result, TopAbs_ShapeEnum.TopAbs_SOLID);
            if (!solids.More)
                throw new InvalidOperationException("Der Schnitt hat keinen Volumenkörper ergeben.");
            solids.Next();
            if (solids.More)
                throw new InvalidOperationException("Der Schnitt würde den STEP-Körper in mehrere Teile trennen.");
            using var analyzer = new BRepCheck_Analyzer(result);
            double volume = Volume(result);
            if (!analyzer.IsValid() || !double.IsFinite(volume) || volume <= 0 || originalVolume - volume <= 1e-7)
                throw new InvalidOperationException("Der Schnitt entfernt kein Material oder erzeugt einen ungültigen Körper.");
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static TopoDS_Shape MakeWallTool(Vector3 center, gp_Dir axisDirection, Vector3 extrusion, Vector3 major,
        double radius, double straightHalf, double depth)
    {
        if (straightHalf == 0)
            return MakeCylinder(center, axisDirection, radius, depth);

        Vector3 minor = extrusion.Cross(major);
        using var bridge = MakeBox(center - (major * straightHalf) - (minor * radius),
            extrusion, major, 2 * straightHalf, 2 * radius, depth);
        using var firstEnd = MakeCylinder(center - (major * straightHalf), axisDirection, radius, depth);
        using var firstJoin = new BRepAlgoAPI_Fuse(bridge, firstEnd);
        if (!firstJoin.IsDone)
            throw new InvalidOperationException("Das STEP-Langlochwerkzeug konnte nicht aufgebaut werden.");
        using var firstShape = firstJoin.Shape;
        using var secondEnd = MakeCylinder(center + (major * straightHalf), axisDirection, radius, depth);
        using var completed = new BRepAlgoAPI_Fuse(firstShape, secondEnd);
        if (!completed.IsDone)
            throw new InvalidOperationException("Das STEP-Langlochwerkzeug konnte nicht aufgebaut werden.");
        return completed.Shape;
    }

    private static TopoDS_Shape MakeBox(Vector3 origin, Vector3 direction, Vector3 xDirection,
        double width, double height, double depth)
    {
        using var point = new gp_Pnt(origin.X, origin.Y, origin.Z);
        using var normal = new gp_Dir(direction.X, direction.Y, direction.Z);
        using var xAxis = new gp_Dir(xDirection.X, xDirection.Y, xDirection.Z);
        using var axis = new gp_Ax2(point, normal, xAxis);
        using var box = new BRepPrimAPI_MakeBox(axis, width, height, depth);
        return box.Shape;
    }

    private static TopoDS_Shape MakeCylinder(Vector3 origin, gp_Dir direction, double radius, double depth)
    {
        using var point = new gp_Pnt(origin.X, origin.Y, origin.Z);
        using var axis = new gp_Ax2(point, direction);
        using var cylinder = new BRepPrimAPI_MakeCylinder(axis, radius, depth);
        return cylinder.Shape;
    }

    private static Result<TubeScene> FailureScene(TubeModel model, string code, string message)
    {
        var imported = model.ImportedBody!;
        return CreateEditedScene(imported, imported.Mesh, MeshTopology.Analyze(imported.Mesh), [],
            model.Features.Select(feature => new FeatureFailure(feature.Id, code, message)).ToArray());
    }

    private static Result<TubeScene> CreateEditedScene(ImportedStepBody imported, TriangleMesh mesh,
        MeshTopologyReport topology, IReadOnlyList<Guid> applied, IReadOnlyList<FeatureFailure> failures)
    {
        var section = new ProfileSection(imported.Section.Outer, imported.Section.Voids);
        var tags = Enumerable.Repeat(new FaceTag(SolidFaceKind.OuterSurface, 0, null, null), mesh.TriangleCount).ToArray();
        var solid = new TubeSolid(mesh, tags, [], applied, failures, topology);
        return Result<TubeScene>.Success(new TubeScene(section, mesh, solid, [], [], mesh.Bounds)
        {
            InteriorContours = imported.InteriorContours,
            EndContours = imported.EndContours,
        });
    }
}
