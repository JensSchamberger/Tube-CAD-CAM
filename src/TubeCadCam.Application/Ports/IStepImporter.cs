using TubeCadCam.Cad;
using TubeCadCam.Domain.Common;

namespace TubeCadCam.Application.Ports;

public interface IStepImporter
{
    Task<Result<TubeModel>> ImportAsync(Stream step, CancellationToken ct = default);

    async Task<Result<IReadOnlyList<TubeModel>>> ImportPartsAsync(Stream step, CancellationToken ct = default)
    {
        var result = await ImportAsync(step, ct).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<IReadOnlyList<TubeModel>>.Success([result.Value], result.Issues)
            : Result<IReadOnlyList<TubeModel>>.Failure(result.Issues);
    }
}
