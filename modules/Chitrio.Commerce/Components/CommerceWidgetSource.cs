using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Smartstore.Core.Widgets;

namespace Chitrio.Commerce.Components;

/// <summary>Puts the module's boxes into existing zones without the owner having to activate a widget.</summary>
public class CommerceWidgetSource : IWidgetSource
{
    private readonly IHttpContextAccessor _http;

    public CommerceWidgetSource(IHttpContextAccessor http) => _http = http;

    public int Order => 500;

    public Task<IEnumerable<Widget>> GetWidgetsAsync(IWidgetZone zone, bool isPublicArea, object model = null)
    {
        IEnumerable<Widget> result = null;
        var rd = _http.HttpContext?.GetRouteData();
        string controller = rd?.Values["controller"] as string ?? "", action = rd?.Values["action"] as string ?? "";

        switch (zone.Name)
        {
            case "productdetails_delivery_check" when isPublicArea:
                result = new Widget[] { new ComponentWidget(typeof(ChPincodeViewComponent), new { place = "product" }) };
                break;
            case "order_summary_totals_before" when isPublicArea && controller.EqualsNoCase("ShoppingCart") && action.EqualsNoCase("Cart"):
                result = new Widget[] { new ComponentWidget(typeof(ChPincodeViewComponent), new { place = "cart" }) };
                break;
            case "checkout_completed_top" when isPublicArea:
                result = new Widget[] { new ComponentWidget(typeof(ChOrderExtrasViewComponent), new { place = "completed" }) };
                break;
            case "orderdetails_page_overview" when isPublicArea:
                result = new Widget[] { new ComponentWidget(typeof(ChOrderExtrasViewComponent), new { place = "details" }) };
                break;
            case "order_edit_top" when !isPublicArea:
                result = new Widget[] { new ComponentWidget(typeof(ChAdminOrderViewComponent)) };
                break;
        }
        return Task.FromResult(result);
    }
}
