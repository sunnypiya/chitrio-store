using Chitrio.ReviewCard.Settings;
using Smartstore.Core.Stores;
using Smartstore.Core.Widgets;
using Smartstore.Core.Configuration;

namespace Chitrio.ReviewCard.Components;

/// <summary>Optional "review us on Google" block on the shop pages (off by default, owner switches it on).</summary>
public class ReviewCardWidgetSource : IWidgetSource
{
    private readonly ISettingFactory _settingFactory;
    private readonly IStoreContext _storeContext;

    public ReviewCardWidgetSource(ISettingFactory settingFactory, IStoreContext storeContext)
    {
        _settingFactory = settingFactory;
        _storeContext = storeContext;
    }

    public int Order => 600;

    public async Task<IEnumerable<Widget>> GetWidgetsAsync(IWidgetZone zone, bool isPublicArea, object model = null)
    {
        if (!isPublicArea || zone == null) return null;
        if (zone.Name != "footer_before" && zone.Name != "orderdetails_page_overview") return null;

        try
        {
            var s = await _settingFactory.LoadSettingsAsync<ReviewCardSettings>(_storeContext.CurrentStore.Id);
            if (!s.ShowOnStore || string.IsNullOrWhiteSpace(s.ReviewInput)) return null;
            var place = s.StorePlace == "orders" ? "orderdetails_page_overview" : "footer_before";
            if (zone.Name != place) return null;
            return new Widget[] { new ComponentWidget(typeof(ReviewLinkViewComponent)) };
        }
        catch
        {
            return null; // never break a shop page
        }
    }
}
