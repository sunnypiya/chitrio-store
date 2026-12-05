using System.Net;
using System.Text.Json;
using Chitrio.TryOn.Core;
using Chitrio.TryOn.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;
using Smartstore.Core.Widgets;

namespace Chitrio.TryOn.Filters;

/// <summary>
/// On the admin product Edit page: one small "Customer try" picker in the toolbar (Auto / Try on / In your room / Off, and
/// for a room item where it goes). Saved at once by a tiny script; never breaks the page.
/// </summary>
public class ProductLookAdminFilter : IAsyncActionFilter
{
    private readonly IWidgetProvider _widgets;
    private readonly TryOnSettings _settings;
    private readonly SmartDbContext _db;

    public ProductLookAdminFilter(IWidgetProvider widgets, TryOnSettings settings, SmartDbContext db)
    {
        _widgets = widgets;
        _settings = settings;
        _db = db;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        string action = context.ActionDescriptor.RouteValues.TryGetValue("action", out var a) ? a : "";
        if (action == "Edit" && _settings.Enabled && context.ActionArguments.TryGetValue("id", out var idObj) && idObj is int id)
        {
            try
            {
                var p = await _db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
                if (p != null)
                {
                    string mode = p.GenericAttributes.Get<string>(LookCore.ProductModeKey) ?? "auto";
                    string place = p.GenericAttributes.Get<string>(LookCore.ProductModeKey + ".Placement") ?? "";
                    string Opt(string v, string label, string cur) => $"<option value=\"{v}\"{(v == cur ? " selected" : "")}>{label}</option>";
                    string html =
                        "<span class=\"chlook-admin\" data-chlook-admin=\"" + WebUtility.HtmlEncode(JsonSerializer.Serialize(new { productId = id, url = "/admin/lookadmin/saveproductmode" })) + "\">" +
                        "<label>Customer try</label>" +
                        "<select class=\"form-control form-control-sm\" data-chlook=\"mode\">" + Opt("auto", "Auto", mode) + Opt("tryon", "Try on (clothes)", mode) +
                        Opt("room", "In your room", mode) + Opt("off", "Off", mode) + "</select>" +
                        "<select class=\"form-control form-control-sm\" data-chlook=\"placement\">" + Opt("", "Place: auto", place) + Opt("floor", "Floor", place) +
                        Opt("wall", "Wall", place) + Opt("table", "Table", place) + "</select></span>";
                    _widgets.RegisterHtml("admin_button_toolbar_before", new HtmlString(html));
                    _widgets.RegisterHtml("admin_content_after", new HtmlString("<script src=\"/Modules/Chitrio.TryOn/chitrio-look-admin.js?v=1\" defer></script>"));
                }
            }
            catch { /* never break the product page */ }
        }
        await next();
    }
}
