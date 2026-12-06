using Chitrio.TryOn.Core;
using Chitrio.TryOn.Models;
using Chitrio.TryOn.Services;
using Chitrio.TryOn.Settings;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Web.Components;

namespace Chitrio.TryOn.Components;

/// <summary>The "Mujh par try karein" / "Apni jagah mein dekhein" button + its bottom sheet, for the right products only.</summary>
public class ChLookViewComponent : SmartViewComponent
{
    private readonly LookProducts _products;
    private readonly LookClient _client;

    public ChLookViewComponent(LookProducts products, LookClient client)
    {
        _products = products;
        _client = client;
    }

    public async Task<IViewComponentResult> InvokeAsync(int productId)
    {
        int storeId = Services.StoreContext.CurrentStore.Id;
        var s = await Services.SettingFactory.LoadSettingsAsync<TryOnSettings>(storeId);
        if (!s.Enabled) return Empty();
        var info = await _products.GetAsync(productId, s);
        if (info == null || info.Mode == LookMode.None || !await _client.ConfiguredAsync(storeId)) return Empty();
        string secret = await _products.SecretAsync(s, storeId);
        var visitor = Services.WorkContext.CurrentCustomer?.CustomerGuid ?? Guid.Empty;
        if (visitor == Guid.Empty) return Empty();
        // Country gate: plain English lines and a neutral share button outside India.
        var gate = (HttpContext.RequestServices.GetService(typeof(ChPack)) as ChPack)?.Get() ?? PackGate.India;
        return View(new LookWidgetModel
        {
            PlainEnglish = !gate.Hindi,
            WhatsAppShare = gate.WhatsAppOrder || gate.WhatsAppOptIn,
            ProductId = productId,
            Mode = info.Mode == LookMode.TryOn ? "tryon" : "room",
            Token = LookCore.MintToken(secret, productId, visitor, DateTimeOffset.UtcNow),
            Hindi = Services.WorkContext.WorkingLanguage?.UniqueSeoCode == "hi",
            ProductName = info.Name,
        });
    }
}
