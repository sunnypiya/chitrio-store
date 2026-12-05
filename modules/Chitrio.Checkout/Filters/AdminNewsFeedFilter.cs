using Chitrio.Checkout.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core.Widgets;

namespace Chitrio.Checkout.Filters;

/// <summary>Hides the vendor news card on the admin dashboard (the call itself is stopped by <see cref="NewsFeedBlockHandler"/>).</summary>
public class AdminNewsFeedFilter : IActionFilter
{
    private readonly ChitrioCheckoutSettings _settings;
    private readonly IWidgetProvider _widgets;

    public AdminNewsFeedFilter(ChitrioCheckoutSettings settings, IWidgetProvider widgets)
    {
        _settings = settings;
        _widgets = widgets;
    }

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (_settings.HideAdminNewsFeed)
        {
            _widgets.RegisterHtml("admin_dashboard_before", new HtmlString("<style>.news-feed,.dashboard-widget.news-feed{display:none!important}</style>"));
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}

/// <summary>
/// The admin news card posts the shop URL, IP and module list to the vendor every few hours and can stall the dashboard.
/// We answer it locally with an empty feed.
/// </summary>
public class NewsFeedBlockHandler : System.Net.Http.DelegatingHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
    {
        var u = request.RequestUri;
        if (u != null && u.Host.EndsWith("smartstore.com", StringComparison.OrdinalIgnoreCase)
            && u.AbsolutePath.Contains("/NewsFeed/", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent("[]", System.Text.Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
        }

        return base.SendAsync(request, cancellationToken);
    }
}
