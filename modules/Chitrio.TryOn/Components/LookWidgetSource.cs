using Smartstore.Core.Widgets;
using Smartstore.Web.Models.Catalog;

namespace Chitrio.TryOn.Components;

/// <summary>Puts the shopper button under the product pictures, without the owner having to activate a widget.</summary>
public class LookWidgetSource : IWidgetSource
{
    public int Order => 600;

    public Task<IEnumerable<Widget>> GetWidgetsAsync(IWidgetZone zone, bool isPublicArea, object model = null)
    {
        IEnumerable<Widget> result = null;
        if (isPublicArea && zone.Name == "productdetails_pictures_bottom" && model is ProductDetailsModel m && m.Id > 0)
            result = new Widget[] { new ComponentWidget(typeof(ChLookViewComponent), new { productId = m.Id }) };
        return Task.FromResult(result);
    }
}
