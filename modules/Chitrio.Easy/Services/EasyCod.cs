using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;

namespace Chitrio.Easy.Services;

/// <summary>
/// "COD saved" numbers for the daily summary, read from the COD shield's order attributes (Chitrio.Commerce writes them;
/// no code reference): risky COD orders the buyer confirmed (or paid online) and risky orders stopped before dispatch.
/// </summary>
public static class EasyCod
{
    public static async Task<(int Confirmed, int Stopped)> SinceAsync(SmartDbContext db, DateTime fromUtc)
    {
        var decided = await db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == "Order" && g.Key == "Chitrio.Cod.DecidedUtc").Select(g => new { g.EntityId, g.Value }).ToListAsync();
        var ids = decided.Where(d => DateTime.TryParse(d.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) && t >= fromUtc)
            .Select(d => d.EntityId).ToList();
        if (ids.Count == 0) return (0, 0);
        var states = await db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == "Order" && g.Key == "Chitrio.Cod.State" && ids.Contains(g.EntityId)).Select(g => g.Value).ToListAsync();
        return (states.Count(v => v is "confirmed" or "prepay"), states.Count(v => v is "declined" or "expired"));
    }
}
