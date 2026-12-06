using System.Threading;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Configuration;
using Smartstore.Core.Stores;
using Smartstore.Scheduling;

namespace Chitrio.Commerce.Tasks;

/// <summary>Every 5 minutes: COD orders whose buyer did not answer in time get one reminder, or are cancelled (shop's choice).</summary>
public class CodShieldTask : ITask
{
    private readonly CodShieldService _shield;
    private readonly ISettingFactory _settings;
    private readonly IStoreContext _storeContext;
    private readonly IOrderProcessingService _orders;

    private readonly ChPack _pack;

    public CodShieldTask(CodShieldService shield, ISettingFactory settings, IStoreContext storeContext, IOrderProcessingService orders, ChPack pack)
    {
        _pack = pack;
        _shield = shield;
        _settings = settings;
        _storeContext = storeContext;
        _orders = orders;
    }

    public async Task Run(TaskExecutionContext ctx, CancellationToken cancelToken = default)
    {
        if (!(await _pack.GetAsync()).CodShield) return;
        foreach (var store in _storeContext.GetAllStores())
        {
            var s = await _settings.LoadSettingsAsync<CommerceSettings>(store.Id);
            if (s.CodShieldEnabled) await _shield.RunDueAsync(store.Id, s, _orders, cancelToken);
        }
    }
}
