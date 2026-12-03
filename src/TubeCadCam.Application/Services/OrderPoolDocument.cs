using TubeCadCam.Cad;

namespace TubeCadCam.Application.Services;

public sealed record OrderPoolDocumentEntry(TubeModel Model, string Material, string Quantity);

public sealed record OrderPoolDocument(IReadOnlyList<OrderPoolDocumentEntry> Entries,
    string StockLengthMm, string KerfMm, string StartTrimMm, string EndTrimMm,
    string SeparationLeadInMm, bool WasPlanned, IReadOnlyList<OrderPoolStock>? Stock = null,
    IReadOnlyList<OrderPoolPreviewEdits>? PreviewEdits = null, bool ShareMatchingMiters = false);
