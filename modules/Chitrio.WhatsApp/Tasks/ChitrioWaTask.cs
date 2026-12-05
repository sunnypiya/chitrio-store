using System.Threading;
using Chitrio.WhatsApp.Services;
using Chitrio.WhatsApp.Settings;
using Smartstore.Core.Configuration;
using Smartstore.Core.Stores;
using Smartstore.Scheduling;

namespace Chitrio.WhatsApp.Tasks;

/// <summary>Every minute: report new orders, buyer order updates and carts left behind to Chitrio. Does nothing while off.</summary>
public class ChitrioWaTask : ITask
{
    private readonly WaEventService _events;
    private readonly ISettingFactory _settings;
    private readonly IStoreContext _storeContext;
    private readonly ISettingService _settingService;
    private readonly Smartstore.Core.Data.SmartDbContext _db;

    public ChitrioWaTask(WaEventService events, ISettingFactory settings, IStoreContext storeContext, ISettingService settingService, Smartstore.Core.Data.SmartDbContext db)
    {
        _events = events;
        _settings = settings;
        _storeContext = storeContext;
        _settingService = settingService;
        _db = db;
    }

    public async Task Run(TaskExecutionContext ctx, CancellationToken cancelToken = default)
    {
        var s = await _settings.LoadSettingsAsync<ChitrioWaSettings>(_storeContext.CurrentStore.Id);
        if (!s.Enabled) return;
        if (s.ActiveSinceUtc == null)
        {
            // Switched on outside the settings page (import, SQL): start from now, never alert old orders.
            s.ActiveSinceUtc = DateTime.UtcNow;
            await _settingService.ApplySettingAsync(s, x => x.ActiveSinceUtc, _storeContext.CurrentStore.Id);
            await _db.SaveChangesAsync(cancelToken);
            return;
        }
        await _events.RunAsync(s, cancelToken);
    }
}
