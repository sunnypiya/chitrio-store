using System.Globalization;
using Smartstore.Data;
using Smartstore.Data.Caching;

namespace Chitrio.Locale.Services;

public class TaxRow
{
    public int Id { get; set; }
    public int TaxCategoryId { get; set; }
    public int CountryId { get; set; }
    public int StateProvinceId { get; set; }
    public decimal Percentage { get; set; }
}

public class WeightRow
{
    public int Id { get; set; }
    public decimal FromWeight { get; set; }
    public decimal ToWeight { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// The rate tables of the bundled Smartstore.Tax ("Tax by region") and Smartstore.ShippingByWeight modules.
/// We do not reference those assemblies (thin module), so the two tables are read and written with plain SQL.
/// </summary>
public class RawTables
{
    private readonly SmartDbContext _db;
    private readonly IDbCache _dbCache;

    public RawTables(SmartDbContext db)
    {
        _db = db;
        _dbCache = ((Microsoft.EntityFrameworkCore.Infrastructure.IInfrastructure<IServiceProvider>)db).Instance.GetService(typeof(IDbCache)) as IDbCache;
    }

    private string Q(string identifier) => _db.DataProvider.EncloseIdentifier(identifier);
    private static string N(decimal d) => d.ToString("0.####", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- TaxRate (Tax.CountryStateZip)

    public Task<List<TaxRow>> TaxRowsAsync(int countryId)
        => _db.Database.SqlQueryRaw<TaxRow>($"SELECT Id, TaxCategoryId, CountryId, StateProvinceId, Percentage FROM TaxRate WHERE CountryId = {countryId}").ToListAsync();

    public async Task<int> TaxRowCountAsync(int countryId)
        => (await TaxRowsAsync(countryId)).Count;

    public async Task SetTaxRateAsync(int taxCategoryId, int countryId, int stateProvinceId, decimal percent)
    {
        await _db.Database.ExecuteSqlRawAsync($"DELETE FROM TaxRate WHERE CountryId = {countryId} AND StateProvinceId = {stateProvinceId}");
        await _db.Database.ExecuteSqlRawAsync($"INSERT INTO TaxRate (TaxCategoryId, CountryId, StateProvinceId, Zip, Percentage) VALUES ({taxCategoryId}, {countryId}, {stateProvinceId}, NULL, {N(percent)})");
        _dbCache?.Clear();
    }

    public async Task DeleteTaxRowAsync(int id, int countryId)
    {
        await _db.Database.ExecuteSqlRawAsync($"DELETE FROM TaxRate WHERE Id = {id} AND CountryId = {countryId}");
        _dbCache?.Clear();
    }

    /// <summary>Keeps only this country's rows and points them at the shop's one tax category.</summary>
    public async Task TidyTaxRowsAsync(int countryId, int taxCategoryId)
    {
        await _db.Database.ExecuteSqlRawAsync($"DELETE FROM TaxRate WHERE CountryId <> {countryId}");
        await _db.Database.ExecuteSqlRawAsync($"UPDATE TaxRate SET TaxCategoryId = {taxCategoryId} WHERE CountryId = {countryId}");
        _dbCache?.Clear();
    }

    // ---------------------------------------------------------------- ShippingByWeight (Smartstore.ShippingByWeight)

    public Task<List<WeightRow>> WeightRowsAsync(int shippingMethodId)
        => _db.Database.SqlQueryRaw<WeightRow>($"SELECT Id, {Q("From")} AS FromWeight, {Q("To")} AS ToWeight, ShippingChargeAmount AS Amount FROM ShippingByWeight WHERE ShippingMethodId = {shippingMethodId} ORDER BY {Q("From")}").ToListAsync();

    /// <summary>Replaces the weight bands of one shipping method. Bands are "up to X: price"; the last band has no upper limit.</summary>
    public async Task ReplaceWeightRowsAsync(int shippingMethodId, IList<Core.WeightBand> bands)
    {
        await _db.Database.ExecuteSqlRawAsync($"DELETE FROM ShippingByWeight WHERE ShippingMethodId = {shippingMethodId}");
        decimal from = 0m;
        for (var i = 0; i < bands.Count; i++)
        {
            var to = i == bands.Count - 1 ? 999999m : bands[i].UpTo;
            // A band with price 0 would read as "no row": keep a tiny floor so "free" bands still match (the provider returns 0 for amounts <= 0 anyway).
            await _db.Database.ExecuteSqlRawAsync(
                $"INSERT INTO ShippingByWeight (StoreId, CountryId, Zip, ShippingMethodId, {Q("From")}, {Q("To")}, UsePercentage, ShippingChargePercentage, ShippingChargeAmount, SmallQuantitySurcharge, SmallQuantityThreshold) " +
                $"VALUES (0, 0, NULL, {shippingMethodId}, {N(from)}, {N(to)}, 0, 0, {N(bands[i].Price)}, 0, 0)");
            from = bands[i].UpTo + 0.0001m;
        }
        _dbCache?.Clear();
    }
}
