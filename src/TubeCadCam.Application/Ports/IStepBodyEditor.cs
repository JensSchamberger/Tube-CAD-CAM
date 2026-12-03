using TubeCadCam.Cad;
using TubeCadCam.Domain.Common;

namespace TubeCadCam.Application.Ports;

public interface IStepBodyEditor
{
    Result<TubeScene> BuildEditedScene(TubeModel model);
}
