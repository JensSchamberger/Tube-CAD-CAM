using System.Text.Json.Serialization;
using TubeCadCam.Geometry;

namespace TubeCadCam.Cad;

/// <summary>
/// Rigid mapping between OpenCascade's transferred STEP coordinates in millimetres and tube coordinates.
/// The three tube axes and the tube origin are expressed in the transferred STEP frame.
/// </summary>
public sealed record StepCoordinateTransform
{
    private const double BasisTolerance = 1e-9;

    public StepCoordinateTransform(Vector3 sourceOrigin, Vector3 tubeXAxis, Vector3 tubeYAxis, Vector3 tubeZAxis, bool isAxisConfirmed)
    {
        if (!double.IsFinite(sourceOrigin.X) || !double.IsFinite(sourceOrigin.Y) || !double.IsFinite(sourceOrigin.Z))
            throw new ArgumentException("The STEP origin must contain finite coordinates.", nameof(sourceOrigin));
        if (!IsUnit(tubeXAxis) || !IsUnit(tubeYAxis) || !IsUnit(tubeZAxis) ||
            Math.Abs(tubeXAxis.Dot(tubeYAxis)) > BasisTolerance ||
            (tubeXAxis.Cross(tubeYAxis) - tubeZAxis).Length > BasisTolerance)
            throw new ArgumentException("The STEP coordinate transform requires a right-handed orthonormal basis.");

        SourceOrigin = sourceOrigin;
        TubeXAxis = tubeXAxis;
        TubeYAxis = tubeYAxis;
        TubeZAxis = tubeZAxis;
        IsAxisConfirmed = isAxisConfirmed;
    }

    [JsonRequired, JsonInclude]
    public Vector3 SourceOrigin { get; private init; }

    [JsonRequired, JsonInclude]
    public Vector3 TubeXAxis { get; private init; }

    [JsonRequired, JsonInclude]
    public Vector3 TubeYAxis { get; private init; }

    [JsonRequired, JsonInclude]
    public Vector3 TubeZAxis { get; private init; }

    /// <summary>Whether the import resolved an axis from the analytic faces.</summary>
    [JsonRequired, JsonInclude]
    public bool IsAxisConfirmed { get; private init; }

    public Vector3 ToTubePoint(Vector3 point) => ToTubeDirection(point - SourceOrigin);

    public Vector3 ToSourcePoint(Vector3 point) => SourceOrigin + ToSourceDirection(point);

    public Vector3 ToTubeDirection(Vector3 direction) =>
        new(TubeXAxis.Dot(direction), TubeYAxis.Dot(direction), TubeZAxis.Dot(direction));

    public Vector3 ToSourceDirection(Vector3 direction) =>
        (TubeXAxis * direction.X) + (TubeYAxis * direction.Y) + (TubeZAxis * direction.Z);

    private static bool IsUnit(Vector3 direction) => Math.Abs(direction.Length - 1) <= BasisTolerance;
}
