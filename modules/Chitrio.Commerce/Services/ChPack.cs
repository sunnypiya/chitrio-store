using System.Threading.Tasks;
using Smartstore.Core.Configuration;

using Chitrio.Commerce.Core;

namespace Chitrio.Commerce.Services;

/// <summary>Reads the country gate once per request (scoped). See <see cref="PackGate"/>.</summary>
public class ChPack
{
    private readonly ISettingService _settings;
    private PackGate _gate;

    public ChPack(ISettingService settings) => _settings = settings;

    public async Task<PackGate> GetAsync()
    {
        if (_gate != null) return _gate;
        try
        {
            var cc = await _settings.GetSettingByKeyAsync<string>(PackGate.CountryKey, null, 0);
            var json = await _settings.GetSettingByKeyAsync<string>(PackGate.PackKey, null, 0);
            _gate = PackGate.Parse(cc, json);
        }
        catch { _gate = PackGate.India; }
        return _gate;
    }

    public PackGate Get()
    {
        if (_gate != null) return _gate;
        try
        {
            _gate = PackGate.Parse(_settings.GetSettingByKey<string>(PackGate.CountryKey, null, 0), _settings.GetSettingByKey<string>(PackGate.PackKey, null, 0));
        }
        catch { _gate = PackGate.India; }
        return _gate;
    }
}
