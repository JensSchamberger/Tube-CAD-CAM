using TubeCadCam.Geometry;

namespace TubeCadCam.Cam;

public enum MotionKind { Rapid, Pierce, LeadIn, Cut, LeadOut, Mark, Separation, Bridge }

/// <summary>A straight motion segment in part coordinates, in millimetres.</summary>
public sealed record PartMotion(MotionKind Kind, Vector3 Start, Vector3 End)
{
    public bool StartsContour { get; init; }
}

/// <summary>Explicit ordered machining geometry supplied for a part.</summary>
public sealed record PartMotionProgram(string PartId, IReadOnlyList<PartMotion> Motions);
