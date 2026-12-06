using System.Net;
using System.Text.Json;
using Chitrio.AI.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Smartstore.Core.Widgets;

namespace Chitrio.AI.Filters;

/// <summary>
/// Puts the "Photo se product" and "Video banao" buttons on the admin product pages:
///   List   = "Naya product photo se" (opens Create with the photo dialog)
///   Create = "Photo se product"
///   Edit   = "Photo se product" + "Video banao"
/// The dialog itself is one small script + stylesheet from this module's wwwroot.
/// </summary>
public class ProductAdminFilter : IAsyncActionFilter
{
    private readonly IWidgetProvider _widgets;
    private readonly ChitrioAiSettings _settings;

    private readonly Services.ChPack _pack;

    public ProductAdminFilter(IWidgetProvider widgets, ChitrioAiSettings settings, Services.ChPack pack)
    {
        _pack = pack;
        _widgets = widgets;
        _settings = settings;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        string action = context.ActionDescriptor.RouteValues.TryGetValue("action", out var a) ? a : "";
        // Never let the buttons break the admin product pages: any failure here just means no buttons.
        if (action is "List" or "Create" or "Edit")
        {
            try { Register(context, action); } catch { }
        }

        await next();
    }

    private void Register(ActionExecutingContext context, string action)
    {
        {
            int productId = 0;
            if (action == "Edit" && context.ActionArguments.TryGetValue("id", out var idObj) && idObj is int id) productId = id;
            var url = context.HttpContext.RequestServices?.GetService(typeof(IUrlHelperFactory)) is IUrlHelperFactory f ? f.GetUrlHelper(context) : null;
            string Act(string name) => url?.Action(name, "ChitrioAi", new { area = "Admin" }) ?? $"/admin/chitrioai/{name.ToLowerInvariant()}";

            // Country gate: outside India the owner tools speak English (no Hinglish, no rupee, no HSN / GST guess).
            var gate = _pack.Get();
            bool en = !gate.Hindi;
            var cfg = new
            {
                page = action.ToLowerInvariant(),
                productId,
                lengthSec = Math.Clamp(_settings.DefaultLengthSec, 15, 30),
                language = en ? "en" : _settings.DefaultLanguage ?? "hi",
                cur = en ? (gate.Currency ?? "") + " " : null,
                urls = new
                {
                    info = Act("Info"), photo = Act("Photo"), quote = Act("VideoQuote"), start = Act("VideoStart"),
                    status = Act("VideoStatus"), configure = Act("Configure"), text = Act("Text"),
                    create = url?.Action("Create", "Product", new { area = "Admin", chitrioai = "photo" }) ?? "/admin/product/create?chitrioai=photo",
                },
            };
            string json = WebUtility.HtmlEncode(JsonSerializer.Serialize(cfg));

            string buttons = action switch
            {
                "List" => "<a href=\"#\" class=\"btn btn-warning chitrio-ai-btn\" data-chitrio-ai=\"new\">📷 <span>Naya product photo se</span></a>",
                "Create" => "<button type=\"button\" class=\"btn btn-warning chitrio-ai-btn\" data-chitrio-ai=\"photo\">📷 <span>Photo se product</span></button>"
                   + "<button type=\"button\" class=\"btn btn-warning chitrio-ai-btn\" data-chitrio-ai=\"text\">✍️ <span>Description likho</span></button>",
                _ => "<button type=\"button\" class=\"btn btn-warning chitrio-ai-btn\" data-chitrio-ai=\"photo\">📷 <span>Photo se product</span></button>"
                   + "<button type=\"button\" class=\"btn btn-warning chitrio-ai-btn\" data-chitrio-ai=\"text\">✍️ <span>Description likho</span></button>"
                   + "<button type=\"button\" class=\"btn btn-warning chitrio-ai-btn\" data-chitrio-ai=\"video\">🎬 <span>Video banao</span></button>",
            };
            if (en)
            {
                buttons = buttons.Replace("Naya product photo se", "New product from photo").Replace("Photo se product", "Product from photo")
                    .Replace("Description likho", "Write description").Replace("Video banao", "Make video");
            }
            _widgets.RegisterHtml("admin_button_toolbar_before", new HtmlString(buttons));
            _widgets.RegisterHtml("admin_content_after", new HtmlString(
                $"<link rel=\"stylesheet\" href=\"/Modules/Chitrio.AI/chitrio-ai.css?v=2\" />" +
                $"<div id=\"chitrio-ai-config\" data-config=\"{json}\" hidden></div>" +
                (en ? "<script src=\"/Modules/Chitrio.AI/chitrio-ai.en.js?v=1\" defer></script>" : "<script src=\"/Modules/Chitrio.AI/chitrio-ai.js?v=2\" defer></script>")));
        }
    }
}
