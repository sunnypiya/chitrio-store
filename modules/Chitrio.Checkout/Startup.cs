using Chitrio.Checkout.Filters;
using Chitrio.Checkout.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Engine.Builders;
using Smartstore.Web.Controllers;

namespace Chitrio.Checkout;

internal class Startup : StarterBase
{
    public override bool Matches(IApplicationContext appContext) => appContext.IsInstalled;

    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddHttpClient(PincodeService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(4));
        services.AddScoped<PincodeService>();
        services.AddScoped<CountryPackProvider>();
        services.AddTransient<NewsFeedBlockHandler>();
        services.ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler<NewsFeedBlockHandler>());

        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<CheckoutRedirectFilter, CheckoutController>();
            o.Filters.AddEndpointFilter<CheckoutRedirectFilter, IdentityController>().WhenNonAjaxGet();
            o.Filters.AddEndpointFilter<CheckoutRedirectFilter, ShoppingCartController>().WhenNonAjax();
            o.Filters.AddEndpointFilter<StorefrontExtrasFilter, PublicController>().WhenNonAjaxGet();
            o.Filters.AddEndpointFilter<AdminNewsFeedFilter, Smartstore.Admin.Controllers.HomeController>().WhenNonAjaxGet();
        });
    }
}
