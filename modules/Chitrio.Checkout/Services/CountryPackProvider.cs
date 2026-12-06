using Smartstore.Core.Configuration;

namespace Chitrio.Checkout.Services;

/// <summary>Reads the shop's country pack once per request (settings written by the Chitrio.Locale module; no project reference).</summary>
public class CountryPackProvider
{
    private readonly ISettingService _settings;
    private CountryPack _pack;

    public CountryPackProvider(ISettingService settings)
    {
        _settings = settings;
    }

    public async Task<CountryPack> GetAsync()
    {
        if (_pack != null) return _pack;
        try
        {
            var cc = await _settings.GetSettingByKeyAsync<string>(CountryPack.CountryKey, "");
            if (cc.IsEmpty() || cc.Trim().EqualsNoCase("IN")) return _pack = CountryPack.India;
            var json = await _settings.GetSettingByKeyAsync<string>(CountryPack.PackKey, "");
            return _pack = CountryPack.Resolve(cc, json);
        }
        catch
        {
            // A broken setting must never take the checkout down: India is the safe default.
            return _pack = CountryPack.India;
        }
    }
}
