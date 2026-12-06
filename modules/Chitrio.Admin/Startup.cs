using Chitrio.Admin.Filters;
using Chitrio.Admin.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Core;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;
using Smartstore.Engine;
using Smartstore.Engine.Builders;
using Smartstore.Web.Controllers;

namespace Chitrio.Admin;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddScoped<Services.AdminTexts>();
        services.AddScoped<Services.ChPack>();
        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<AdminShellFilter, AdminController>().WhenNonAjaxGet();
            // Module admin pages (Configure of payment, AI, WhatsApp and other modules) derive from ModuleController, not
            // AdminController: without this they showed the stock logo and look. Admin area only, so /easy is untouched.
            o.Filters.AddEndpointFilter<AdminShellFilter, Smartstore.Web.Controllers.ModuleController>().When(c =>
                c.HttpContext.Request.IsNonAjaxGet()
                && string.Equals(c.RouteData.Values["area"] as string, "Admin", StringComparison.OrdinalIgnoreCase));
            o.Filters.AddEndpointFilter<AdminLoginBrandFilter, IdentityController>().WhenNonAjaxGet();
        });
    }

    public override void BuildPipeline(RequestPipelineBuilder builder)
    {
        builder.Configure(StarterOrdering.AfterWorkContextMiddleware, app =>
        {
            app.Use(async (context, next) =>
            {
                // No vendor header on any response.
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.Remove("X-Powered-By");
                    return Task.CompletedTask;
                });

                // A person with only the Shop Owner role (no admin access) who opens /admin goes to Easy mode.
                try
                {
                    var path = context.Request.Path;
                    if (HttpMethods.IsGet(context.Request.Method)
                        && (path.Equals("/admin", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase))
                        && !path.StartsWithSegments("/admin/js") && !path.StartsWithSegments("/admin/images") && !path.StartsWithSegments("/admin/favicon.ico"))
                    {
                        var sp = context.RequestServices;
                        var settings = sp.GetService<ChitrioAdminSettings>();
                        var wc = sp.GetService<IWorkContext>();
                        var customer = wc?.CurrentCustomer;
                        if (settings?.ShopOwnerToEasy == true && customer != null && customer.IsRegistered() && !customer.IsAdmin()
                            && customer.IsInRole("ShopOwner"))
                        {
                            var perms = sp.GetService<IPermissionService>();
                            if (perms != null && !await perms.AuthorizeAsync(Permissions.System.AccessBackend, customer))
                            {
                                context.Response.Redirect("/easy");
                                return;
                            }
                        }
                    }
                }
                catch
                {
                    // fall through to the normal admin
                }

                await next(context);
            });
        });
    }
}
