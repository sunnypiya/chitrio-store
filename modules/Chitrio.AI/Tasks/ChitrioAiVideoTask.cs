using System.Threading;
using Chitrio.AI.Services;
using Chitrio.AI.Settings;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Stores;
using Smartstore.Scheduling;

namespace Chitrio.AI.Tasks;

/// <summary>Every 10 minutes: attach finished product videos; once a month (when switched on): start the video pack.</summary>
public class ChitrioAiVideoTask : ITask
{
    private readonly ChitrioVideoService _video;
    private readonly ISettingFactory _settingFactory;
    private readonly ISettingService _settingService;
    private readonly IStoreContext _storeContext;
    private readonly SmartDbContext _db;

    public ChitrioAiVideoTask(ChitrioVideoService video, ISettingFactory settingFactory, ISettingService settingService, IStoreContext storeContext, SmartDbContext db)
    {
        _db = db;
        _video = video;
        _settingFactory = settingFactory;
        _settingService = settingService;
        _storeContext = storeContext;
    }

    public async Task Run(TaskExecutionContext ctx, CancellationToken cancelToken = default)
    {
        int storeId = _storeContext.CurrentStore.Id;
        var s = await _settingFactory.LoadSettingsAsync<ChitrioAiSettings>(storeId);
        if (!s.ApiKey.HasValue()) return;
        await _video.AttachFinishedAsync(cancelToken);
        string month = DateTime.UtcNow.ToString("yyyy-MM");
        if (s.MonthlyPackEnabled && s.MonthlyPackLastMonth != month)
        {
            var r = await _video.RunPackAsync(s, false, cancelToken);
            // Mark the month first-class: a pack runs once a month even if some videos were skipped.
            await _settingService.ApplySettingAsync("ChitrioAiSettings.MonthlyPackLastMonth", month, storeId);
            await _settingService.ApplySettingAsync("ChitrioAiSettings.MonthlyPackLastResult", string.Join(" ", r.Lines).Truncate(900), storeId);
            await _db.SaveChangesAsync(cancelToken);
        }
    }
}
