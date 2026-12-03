using System.Text.Json;
using TubeCadCam.Application.Services;
using TubeCadCam.Domain.Common;

namespace TubeCadCam.Infrastructure;

public static class JsonOrderPoolStore
{
    private const int SchemaVersion = 2;
    private sealed record FileDocument(int Version, OrderPoolDocument Order);

    public static async Task<Result> SaveAsync(string path, OrderPoolDocument order)
    {
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
                await JsonSerializer.SerializeAsync(stream, new FileDocument(SchemaVersion, order));
            File.Move(temporaryPath, path, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try { File.Delete(temporaryPath); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                System.Diagnostics.Trace.TraceWarning(cleanup.Message);
            }
            return Result.Failure("pool.save-failed", $"Auftrag konnte nicht gespeichert werden. {ex.Message}");
        }
    }

    public static async Task<Result<OrderPoolDocument>> LoadAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var file = await JsonSerializer.DeserializeAsync<FileDocument>(stream);
            if (file is not { Version: 1 or SchemaVersion, Order: { } order } ||
                order is not { Entries: not null, StockLengthMm: not null, KerfMm: not null,
                    StartTrimMm: not null, EndTrimMm: not null, SeparationLeadInMm: not null } ||
                order.Entries.Any(entry => entry is not
                    { Model: { Part: { Profile: not null }, Features: not null }, Material: not null, Quantity: not null }) ||
                order.Stock?.Any(stock => stock is not { Profile: not null, Material: not null }) == true ||
                order.PreviewEdits?.Any(edits => edits is not { BarNumber: > 0, Parts: not null, Bevels: not null }) == true)
                return Result<OrderPoolDocument>.Failure("pool.invalid-document", "Die Datei enthält keinen unterstützten Auftrag.");

            return Result<OrderPoolDocument>.Success(order);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return Result<OrderPoolDocument>.Failure("pool.load-failed", $"Auftrag konnte nicht geöffnet werden. {ex.Message}");
        }
    }
}
