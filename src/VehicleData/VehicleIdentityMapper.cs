using Contracts;

namespace VehicleData;

/// <summary>Maps VehicleData's variant info to the official <see cref="VehicleIdentity"/> contract.</summary>
public static class VehicleIdentityMapper
{
    /// <summary>
    /// The database stores a production range, not a single year, so the caller must pass the model year
    /// the user actually selected; it is rejected if outside the variant's range. VIN is never taken from
    /// the database (it has none).
    /// </summary>
    public static VehicleIdentity ToVehicleIdentity(this VehicleVariantInfo variant, int? modelYear = null, string? vin = null)
    {
        ArgumentNullException.ThrowIfNull(variant);
        if (modelYear is not null)
        {
            var firstYear = variant.YearFrom ?? int.MinValue;
            var lastYear = variant.YearTo ?? int.MaxValue;
            if (modelYear < firstYear || modelYear > lastYear)
                throw new ArgumentOutOfRangeException(nameof(modelYear), "Model year is outside the variant's production range.");
        }
        return new VehicleIdentity(vin, variant.Make, variant.Model, modelYear, variant.Engine, variant.Market);
    }
}
