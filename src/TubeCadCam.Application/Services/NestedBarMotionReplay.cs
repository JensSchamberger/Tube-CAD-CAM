using TubeCadCam.Cam;
using TubeCadCam.Domain.Common;
using TubeCadCam.Geometry;

namespace TubeCadCam.Application.Services;

public sealed record NestedBarMotionFrame(int PlacementIndex, int MotionIndex, MotionKind Kind, Vector3 Position);

/// <summary>Samples a single recorded linear segment in stock coordinates.</summary>
public static class NestedBarMotionReplay
{
    /// <param name="plan">The composed workpiece-space motion plan.</param>
    /// <param name="placementIndex">Zero-based index of the part placement.</param>
    /// <param name="motionIndex">Zero-based index within that placement's recorded motions.</param>
    /// <param name="progress">Fraction of this segment from start (0) to end (1), independent of cycle time.</param>
    public static Result<NestedBarMotionFrame> Sample(
        NestedBarMotionPlan plan, int placementIndex, int motionIndex, double progress)
    {
        if (placementIndex < 0 || placementIndex >= plan.Parts.Count)
            return Result<NestedBarMotionFrame>.Failure("simulation.placement-index", "Die Teileposition ist nicht im Stangenablauf enthalten.");

        var motions = plan.Parts[placementIndex].Motions;
        if (motionIndex < 0 || motionIndex >= motions.Count)
            return Result<NestedBarMotionFrame>.Failure("simulation.motion-index", "Die Bewegung ist nicht im Ablauf dieses Teils enthalten.");
        if (!double.IsFinite(progress) || progress < 0 || progress > 1)
            return Result<NestedBarMotionFrame>.Failure("simulation.progress", "Der Segmentfortschritt muss zwischen 0 und 1 liegen.");

        PartMotion motion = motions[motionIndex];
        Vector3 position = motion.Start * (1 - progress) + motion.End * progress;
        return Result<NestedBarMotionFrame>.Success(new(placementIndex, motionIndex, motion.Kind, position));
    }
}
