using TubeCadCam.Cad;
using TubeCadCam.Domain.Common;
using TubeCadCam.Domain.Profiles;
using TubeCadCam.Nesting;

namespace TubeCadCam.Application.Services;

public sealed record OrderPoolPart(TubeModel Model, int Quantity);
public sealed record OrderPoolStock(ProfileDefinition Profile, string Material, double LengthMm, int Quantity);
public sealed record OrderPoolUnplaced(string Name, int Quantity);
public sealed record OrderPoolPlan(IReadOnlyList<OrderPoolBar> Bars, IReadOnlyList<OrderPoolUnplaced> Unplaced);

public sealed class OrderPoolBar
{
    private readonly BarAssignment _assignment;
    private readonly IReadOnlyDictionary<string, TubeModel> _models;
    private readonly NestedBarPreviewSettings _settings;
    private readonly ProfileDefinition _stockProfile;

    internal OrderPoolBar(int number, BarAssignment assignment, IReadOnlyDictionary<string, TubeModel> models,
        NestedBarPreviewSettings settings, ProfileDefinition stockProfile)
    {
        Number = number;
        _assignment = assignment;
        _models = models;
        _settings = settings;
        _stockProfile = stockProfile;
        Placements = assignment.Placed.Select(part =>
            new NestedBarPreviewPlacement(models[part.PartId].Part.Name, part.OffsetMm, part.LengthMm)).ToArray();
    }

    public int Number { get; }
    public string Material => _assignment.Bar.MaterialId;
    public string Profile => _assignment.Bar.ProfileKey;
    public double LengthMm => _assignment.Bar.LengthMm;
    public double RemnantMm => _assignment.RemnantMm;
    public OrderPoolStock? ReusableRemnant =>
        RemnantMm > 0 && !string.Equals(Material, OrderPoolNesting.UnknownMaterial, StringComparison.OrdinalIgnoreCase)
            ? new(_stockProfile, Material, RemnantMm, 1)
            : null;
    public IReadOnlyList<NestedBarPreviewPlacement> Placements { get; }
    public string PartsSummary => string.Join(", ", Placements.GroupBy(part => part.PartId)
        .Select(group => $"{group.Count()} × {group.Key}"));

    public Result<NestedBarScene> BuildScene() =>
        NestedBarPreview.Build(_assignment, _settings, _models, _stockProfile);

}

public static class OrderPoolNesting
{
    public const int MaximumQuantity = 1000;
    public const string UnknownMaterial = "Unbekannt";

    public static Result<OrderPoolPlan> Plan(IReadOnlyList<OrderPoolPart> parts, double stockLengthMm,
        NestedBarPreviewSettings settings, IReadOnlyList<OrderPoolStock>? inventory = null)
    {
        if (parts.Count == 0)
            return Result<OrderPoolPlan>.Failure("pool.empty", "Der Auftragspool ist leer.");
        if (!IsValidMm(stockLengthMm) || !IsValidMm(settings.KerfMm) || !IsValidMm(settings.StartTrimMm) ||
            !IsValidMm(settings.EndTrimMm) ||
            (inventory is null && stockLengthMm <= settings.StartTrimMm + settings.EndTrimMm))
            return Result<OrderPoolPlan>.Failure("pool.invalid-stock", "Rohstangenlänge, Schnittspalt und Beschnitte prüfen.");
        if (!settings.HasValidSeparationLeadIn)
            return Result<OrderPoolPlan>.Failure("nesting.separation-lead", NestedBarPreviewSettings.LeadInError);
        if (parts.Any(part => part.Quantity is < 1 or > MaximumQuantity) ||
            parts.Sum(part => (long)part.Quantity) > MaximumQuantity)
            return Result<OrderPoolPlan>.Failure("pool.invalid-quantity", $"Je Auftrag sind insgesamt 1 bis {MaximumQuantity} Teile möglich.");
        if (inventory?.Any(stock => !IsValidMm(stock.LengthMm) || stock.LengthMm <= 0 ||
            stock.Quantity is < 1 or > MaximumQuantity || stock.Profile is null ||
            string.IsNullOrWhiteSpace(stock.Material) ||
            string.Equals(stock.Material, UnknownMaterial, StringComparison.OrdinalIgnoreCase)) == true)
            return Result<OrderPoolPlan>.Failure("pool.invalid-inventory", "Länge, Menge, Profil und Material der Bestandsstangen prüfen.");
        var available = inventory?.ToList();

        var groups = new List<List<(OrderPoolPart Part, string Id)>>();
        for (int i = 0; i < parts.Count; i++)
        {
            OrderPoolPart part = parts[i];
            var validation = part.Model.Validate();
            if (validation.Any(issue => issue.Severity == IssueSeverity.Error))
                return Result<OrderPoolPlan>.Failure(validation);
            var group = groups.FirstOrDefault(existing =>
                !string.Equals(part.Model.Part.MaterialId, UnknownMaterial, StringComparison.OrdinalIgnoreCase) &&
                existing[0].Part.Model.Part.MaterialId == part.Model.Part.MaterialId &&
                NestedBarSceneBuilder.ProfilesMatch(existing[0].Part.Model.Part.Profile, part.Model.Part.Profile));
            if (group is null)
            {
                group = [];
                groups.Add(group);
            }
            group.Add((part, $"Teil-{i + 1:D4}"));
        }

        var bars = new List<OrderPoolBar>();
        var unplaced = new List<OrderPoolUnplaced>();
        NestingSettings nestingSettings = settings.ToNestingSettings();
        foreach (var group in groups)
        {
            var section = group[0].Part.Model.Part;
            var models = group.ToDictionary(item => item.Id, item => item.Part.Model, StringComparer.Ordinal);
            var requests = group.Select(item => new NestingPart(item.Id, section.Profile.ProfileKey, section.MaterialId,
                item.Part.Model.Part.LengthMm, item.Part.Quantity));
            int demand = group.Sum(item => item.Part.Quantity);
            var matchingStock = available?.Where(stock => stock.Material == section.MaterialId &&
                NestedBarSceneBuilder.ProfilesMatch(stock.Profile, section.Profile)).ToArray();
            var lengths = matchingStock is null
                ? Enumerable.Repeat(stockLengthMm, demand)
                : matchingStock.GroupBy(stock => stock.LengthMm)
                    .SelectMany(group => Enumerable.Repeat(group.Key, (int)Math.Min(demand, group.Sum(stock => (long)stock.Quantity))));
            var stock = lengths.Select((length, index) =>
                new StockBar($"Rohstange-{index + 1:D4}", section.Profile.ProfileKey, section.MaterialId, length));
            NestingResult result = BarNester.Nest(requests, stock, nestingSettings, MiterNesting.Create(settings, models));
            if (matchingStock is not null)
            {
                var used = result.Assignments.GroupBy(bar => bar.Bar.LengthMm)
                    .ToDictionary(group => group.Key, group => group.Count());
                foreach (var item in matchingStock)
                {
                    if (!used.TryGetValue(item.LengthMm, out int count) || count == 0)
                        continue;
                    int consumed = Math.Min(item.Quantity, count);
                    available!.Remove(item);
                    if (consumed < item.Quantity)
                        available.Add(item with { Quantity = item.Quantity - consumed });
                    used[item.LengthMm] -= consumed;
                }
            }
            foreach (BarAssignment bar in result.Assignments)
            {
                var renumbered = bar with { Bar = bar.Bar with { BarId = $"Rohstange {bars.Count + 1}" } };
                bars.Add(new OrderPoolBar(bars.Count + 1, renumbered, models, settings, section.Profile));
            }
            unplaced.AddRange(result.Unplaced.Select(part => new OrderPoolUnplaced(models[part.PartId].Part.Name, part.Quantity)));
        }
        return Result<OrderPoolPlan>.Success(new(bars.AsReadOnly(), unplaced.AsReadOnly()));
    }

    private static bool IsValidMm(double value) => double.IsFinite(value) && value >= 0;
}
