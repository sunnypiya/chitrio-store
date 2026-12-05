using Smartstore.Core.Content.Media.Imaging;
using Smartstore.Events;

namespace Chitrio.Checkout.Services;

/// <summary>
/// Serves resized JPEG/PNG product pictures as WebP to browsers that accept it (about 25-35% smaller on phones).
/// Original files are untouched; the thumbnail cache keeps one file per format.
/// </summary>
public class WebPThumbnails : IConsumer
{
    public void HandleEvent(ImageQueryCreatedEvent message, Chitrio.Checkout.Settings.ChitrioCheckoutSettings settings)
    {
        if (!settings.WebPThumbnails) return;
        var q = message.Query;
        if (q == null || q.Format != null) return;
        var ext = message.Extension?.ToLowerInvariant();
        if (ext is not ("jpg" or "jpeg" or "png")) return;
        if (q.MaxWidth == null && q.MaxHeight == null) return;   // only resized thumbnails, never the original download

        var accept = message.HttpContext?.Request.Headers.Accept.ToString();
        if (accept == null || !accept.Contains("image/webp", StringComparison.OrdinalIgnoreCase)) return;

        q.Format = "webp";
        message.HttpContext.Response.Headers["Vary"] = "Accept";
    }
}
