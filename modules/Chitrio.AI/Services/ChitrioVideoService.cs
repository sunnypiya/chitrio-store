using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Chitrio.AI.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Configuration;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;
using Smartstore.Core.Stores;

namespace Chitrio.AI.Services;

/// <summary>
/// "Video banao" behind the admin dialog AND the monthly video pack: start a product video on Chitrio, follow it, and
/// attach the finished mp4 to the product's media (the storefront gallery plays it). One code path for both, so a pack
/// video and a hand-made video behave the same.
/// </summary>
public class ChitrioVideoService
{
    public const string GaJob = "ChitrioAI.VideoJobId";
    public const string GaDoneJob = "ChitrioAI.VideoDoneJobId";
    public const string GaFile = "ChitrioAI.VideoMediaFileId";
    public const string GaAttachedUtc = "ChitrioAI.VideoAttachedUtc";
    public const string GaPackMonth = "ChitrioAI.PackMonth";
    public const long MaxPhotoBytes = 8L * 1024 * 1024;
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> _attachLocks = new();

    private readonly SmartDbContext _db;
    private readonly ChitrioAiClient _client;
    private readonly IMediaService _media;
    private readonly IStoreContext _storeContext;
    private readonly ISettingFactory _settingFactory;
    private readonly ILogger<ChitrioVideoService> _logger;

    public ChitrioVideoService(SmartDbContext db, ChitrioAiClient client, IMediaService media, IStoreContext storeContext,
        ISettingFactory settingFactory, ILogger<ChitrioVideoService> logger)
    {
        _db = db;
        _client = client;
        _media = media;
        _storeContext = storeContext;
        _settingFactory = settingFactory;
        _logger = logger;
    }

    public async Task<ChitrioAiClient.VideoAsk> AskForAsync(Product p, int lengthSec, string language)
    {
        string desc = p.ShortDescription.HasValue() ? p.ShortDescription : StripHtml(p.FullDescription);
        var store = _storeContext.CurrentStore;
        var settings = await _settingFactory.LoadSettingsAsync<ChitrioAiSettings>(store.Id);
        string lang = language is "hi" or "en" or "hinglish" ? language : settings.DefaultLanguage;
        string price = p.Price > 0 ? p.Price.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : null;
        return new ChitrioAiClient.VideoAsk(p.Name, (desc ?? "").Truncate(2500), price, store.Name,
            Math.Clamp(lengthSec <= 0 ? settings.DefaultLengthSec : lengthSec, 15, 30), lang, "9:16");
    }

    /// <summary>The first PHOTO of the product (videos already attached are skipped). Error = the owner's message.</summary>
    public async Task<(byte[] Bytes, string Name, string Error)> FirstPhotoAsync(int productId, CancellationToken ct)
    {
        var files = await _db.ProductMediaFiles.AsNoTracking().Include(x => x.MediaFile)
            .Where(x => x.ProductId == productId).OrderBy(x => x.DisplayOrder).ToListAsync(ct);
        var first = files.FirstOrDefault(x => x.MediaFile != null && x.MediaFile.MediaType == MediaType.Image);
        if (first == null) return (null, null, "Pehle product ki kam se kam ek photo lagayein (Pictures tab), phir video banayein.");
        var info = await _media.GetFileByIdAsync(first.MediaFileId);
        if (info == null) return (null, null, "Product ki photo nahi mili.");
        await using var s = await info.OpenReadAsync();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms, ct);
        if (ms.Length > MaxPhotoBytes) return (null, null, "Product ki photo 8 MB se badi hai. Chhoti photo lagayein.");
        return (ms.ToArray(), info.Name, null);
    }

    public static bool Running(Product p)
    {
        string running = p.GenericAttributes.Get<string>(GaJob);
        return running.HasValue() && running != p.GenericAttributes.Get<string>(GaDoneJob);
    }

    /// <summary>Start a render. Returns Chitrio's answer; on success the job id is stored on the product.</summary>
    public async Task<(ChitrioResult Result, string JobId)> StartAsync(Product p, ChitrioAiClient.VideoAsk ask, byte[] photo, string photoName, int confirmCredits, CancellationToken ct)
    {
        var r = await _client.StartVideoAsync(ask, photo, photoName, confirmCredits, ct);
        if (!r.Ok) return (r, null);
        using var d = JsonDocument.Parse(r.Json);
        string jobId = d.RootElement.TryGetProperty("jobId", out var j) ? j.GetString() : null;
        if (!jobId.HasValue()) return (ChitrioResult.Fail("Video shuru nahi ho paya."), null);
        p.GenericAttributes.Set(GaJob, jobId);
        await _db.SaveChangesAsync(ct);
        return (r, jobId);
    }

    public sealed record Poll(string Status, int ProgressPct, string Error, object Video, int HttpStatus = 200);

    /// <summary>Ask Chitrio where the product's video is; when done, download and attach it once.</summary>
    public async Task<Poll> PollAsync(Product p, CancellationToken ct)
    {
        string jobId = p.GenericAttributes.Get<string>(GaJob);
        if (!jobId.HasValue()) return new Poll("none", 0, null, await LastVideoAsync(p));
        if (jobId == p.GenericAttributes.Get<string>(GaDoneJob)) return new Poll("done", 100, null, await LastVideoAsync(p));

        var r = await _client.VideoStatusAsync(jobId, ct);
        if (!r.Ok) return new Poll("error", 0, r.Error, null, r.Status is >= 400 and < 600 ? r.Status : 502);
        using var d = JsonDocument.Parse(r.Json);
        var root = d.RootElement;
        string status = root.TryGetProperty("status", out var st) ? st.GetString() : "processing";
        int pct = root.TryGetProperty("progressPct", out var pp) && pp.ValueKind == JsonValueKind.Number ? pp.GetInt32() : 0;
        if (status is "failed" or "cancelled")
        {
            p.GenericAttributes.Set(GaJob, (string)null);
            await _db.SaveChangesAsync(ct);
            string err = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : "Video nahi ban paya.";
            return new Poll(status, 0, err, null);
        }
        if (status != "done") return new Poll(status, pct, null, null);

        var gate = _attachLocks.GetOrAdd(p.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await p.GenericAttributes.ReloadAsync();
            if (p.GenericAttributes.Get<string>(GaDoneJob) == jobId) return new Poll("done", 100, null, await LastVideoAsync(p));
            using var buffer = new MemoryStream();
            var dlError = await _client.DownloadVideoAsync(jobId, buffer, ct);
            if (dlError != null) return new Poll("error", 100, "Video ban gaya, par download nahi hua. Thodi der baad dobara kholen.", null, 502);
            buffer.Position = 0;
            string name = $"video-{Slug(p.Name)}-{DateTime.UtcNow:yyyyMMddHHmm}.mp4";
            var saved = await _media.SaveFileAsync(SystemAlbumProvider.Catalog + "/" + name, buffer, false, DuplicateFileHandling.Rename);
            int order = await _db.ProductMediaFiles.Where(x => x.ProductId == p.Id).Select(x => (int?)x.DisplayOrder).MaxAsync(ct) ?? 0;
            _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = saved.Id, DisplayOrder = order + 1 });
            p.GenericAttributes.Set(GaDoneJob, jobId);
            p.GenericAttributes.Set(GaFile, saved.Id);
            p.GenericAttributes.Set(GaAttachedUtc, DateTime.UtcNow.ToString("o"));
            await _db.SaveChangesAsync(ct);
            return new Poll("done", 100, null, new { url = _media.GetUrl(saved, 0, null, false), name = saved.Name });
        }
        finally { gate.Release(); }
    }

    public async Task<object> LastVideoAsync(Product p)
    {
        int id = p.GenericAttributes.Get<int>(GaFile);
        if (id <= 0) return null;
        var f = await _media.GetFileByIdAsync(id);
        return f == null ? null : new { url = _media.GetUrl(f, 0, null, false), name = f.Name };
    }

    // ------------------------------------------------------------------------------------------ monthly pack --

    public sealed record PackPick(int ProductId, string Name, int Sold);

    /// <summary>The month's picks: best sellers of the last 30 days with a photo, no video in the last 60 days, none
    /// already rendering; topped up with the newest published products when the shop has few sales.</summary>
    public async Task<List<PackPick>> PickAsync(int count, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var sold = await _db.OrderItems.AsNoTracking()
            .Where(i => i.Order.CreatedOnUtc >= now.AddDays(-30) && i.Order.OrderStatusId != (int)OrderStatus.Cancelled && !i.Order.Deleted)
            .GroupBy(i => i.ProductId).Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
            .OrderByDescending(x => x.Qty).Take(50).ToListAsync(ct);
        var withPhoto = await _db.ProductMediaFiles.AsNoTracking().Where(x => x.MediaFile.MediaType == MediaType.Image).Select(x => x.ProductId).Distinct().ToListAsync(ct);
        var cutoff = now.AddDays(-60);
        var recentVideo = (await _db.GenericAttributes.AsNoTracking().Where(g => g.KeyGroup == nameof(Product) && g.Key == GaAttachedUtc)
            .Select(g => new { g.EntityId, g.Value }).ToListAsync(ct))
            .Where(g => DateTime.TryParse(g.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) && t >= cutoff)
            .Select(g => g.EntityId).ToHashSet();
        var candidates = sold.Select(s => (s.ProductId, s.Qty)).ToList();
        var newest = await _db.Products.AsNoTracking().Where(x => x.Published && !x.Deleted && withPhoto.Contains(x.Id))
            .OrderByDescending(x => x.CreatedOnUtc).Select(x => x.Id).Take(40).ToListAsync(ct);
        candidates.AddRange(newest.Where(id => candidates.All(c => c.ProductId != id)).Select(id => (id, 0)));
        var picks = new List<PackPick>();
        foreach (var (pid, qty) in candidates)
        {
            if (picks.Count >= count) break;
            if (!withPhoto.Contains(pid) || recentVideo.Contains(pid)) continue;
            var p = await _db.Products.FindByIdAsync(pid, false, ct);
            if (p == null || !p.Published || p.Deleted || Running(p)) continue;
            picks.Add(new PackPick(pid, p.Name, qty));
        }
        return picks;
    }

    public sealed record PackResult(string Month, List<string> Lines);

    /// <summary>Start the month's pack, at most once per calendar month, each video only within the owner's price cap.</summary>
    public async Task<PackResult> RunPackAsync(ChitrioAiSettings s, bool force, CancellationToken ct)
    {
        string month = DateTime.UtcNow.ToString("yyyy-MM");
        var lines = new List<string>();
        if (!s.MonthlyPackEnabled && !force) return new PackResult(month, lines);
        if (!force && s.MonthlyPackLastMonth == month) return new PackResult(month, lines);
        if (!_client.Configured) { lines.Add("Chitrio AI is not set up."); return new PackResult(month, lines); }
        int cap = Math.Max(0, s.MonthlyPackMaxCredits);
        foreach (var pick in await PickAsync(Math.Clamp(s.MonthlyPackCount, 1, 8), ct))
        {
            var p = await _db.Products.FindByIdAsync(pick.ProductId, true, ct);
            var ask = await AskForAsync(p, s.DefaultLengthSec, s.DefaultLanguage);
            var q = await _client.QuoteVideoAsync(ask, ct);
            if (!q.Ok) { lines.Add($"{p.Name}: {q.Error}"); continue; }
            using var qd = JsonDocument.Parse(q.Json);
            int credits = qd.RootElement.TryGetProperty("credits", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : int.MaxValue;
            bool pass = qd.RootElement.TryGetProperty("covered_by_pass", out var cp) && cp.ValueKind == JsonValueKind.True;
            bool enough = qd.RootElement.TryGetProperty("enough", out var en) && en.ValueKind == JsonValueKind.True;
            if (!enough) { lines.Add($"{p.Name}: not enough credits, pack stopped."); break; }
            if (!pass && credits > cap) { lines.Add($"{p.Name}: price {credits} is above the cap {cap}, skipped."); continue; }
            var (photo, photoName, err) = await FirstPhotoAsync(p.Id, ct);
            if (err != null) { lines.Add($"{p.Name}: {err}"); continue; }
            var (r, jobId) = await StartAsync(p, ask, photo, photoName, pass ? 0 : credits, ct);
            if (jobId == null) { lines.Add($"{p.Name}: {r.Error}"); if (r.Status == 402) break; continue; }
            p.GenericAttributes.Set(GaPackMonth, month);
            await _db.SaveChangesAsync(ct);
            lines.Add($"{p.Name}: started ({(pass ? "pass" : credits + " credits")}).");
        }
        _logger.LogInformation("Chitrio monthly video pack {Month}: {Lines}", month, string.Join(" | ", lines));
        return new PackResult(month, lines);
    }

    /// <summary>Attach finished videos without anyone opening the dialog (pack videos, or a closed browser tab).</summary>
    public async Task<int> AttachFinishedAsync(CancellationToken ct)
    {
        var jobs = await _db.GenericAttributes.AsNoTracking().Where(g => g.KeyGroup == nameof(Product) && g.Key == GaJob && g.Value != null && g.Value != "")
            .Select(g => new { g.EntityId, g.Value }).Take(100).ToListAsync(ct);
        var done = (await _db.GenericAttributes.AsNoTracking().Where(g => g.KeyGroup == nameof(Product) && g.Key == GaDoneJob)
            .Select(g => new { g.EntityId, g.Value }).ToListAsync(ct)).ToDictionary(x => x.EntityId, x => x.Value);
        int attached = 0;
        foreach (var j in jobs.Where(j => !done.TryGetValue(j.EntityId, out var v) || v != j.Value).Take(10))
        {
            var p = await _db.Products.FindByIdAsync(j.EntityId, true, ct);
            if (p == null) continue;
            var poll = await PollAsync(p, ct);
            if (poll.Status == "done") attached++;
        }
        return attached;
    }

    public static string StripHtml(string html) =>
        System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html ?? "", "<[^>]+>", " "), @"\s+", " ")).Trim();

    public static string Slug(string s)
    {
        var t = Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return t.Length == 0 ? "product" : t.Length > 40 ? t[..40].Trim('-') : t;
    }
}
