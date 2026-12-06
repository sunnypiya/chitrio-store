using Chitrio.Admin.Settings;
using Smartstore.Collections;
using Smartstore.Core.Content.Menus;
using Smartstore.Core.Widgets.Dashboard;
using Smartstore.Events;

namespace Chitrio.Admin.Services;

/// <summary>
/// 1) Simple admin menu: hides entries a small Indian shop never needs (nothing is deleted; turn SimpleMenu off to see all).
/// 2) Adds "Easy mode" and "About / Source code" to the menu.
/// 3) Dashboard default layout: full width 12 columns, no vendor news card.
/// </summary>
public class AdminMenuConsumer : IConsumer
{
    public static readonly string[] DefaultHidden =
    {
        // catalog
        "product-rules", "checkout-attributes",
        // sales
        "recurring-payments", "gift-cards", "wishlists",
        // customers
        "customer-rules", "online-customers", "external-auth",
        // promotions
        "cart-rules", "affiliates", "newsletter-subscribers", "campaigns",
        // cms
        "widgets",
        // configuration
        "reward-points-settings", "blog-settings", "news-settings", "forum-settings", "dataexchange-settings",
        "tax-providers", "collection-groups", "activity-types",
        // system
        "rulesets", "seo-names",
    };

    // Module entries a shop on our platform does not use (payments/shipping we do not ship, developer tools, SMS gateway).
    private static readonly string[] HiddenModuleControllers =
    {
        "DevTools", "Clickatell", "GoogleMerchantCenter", "PayPal", "AmazonPay", "Stripe"
    };

    public void HandleEvent(MenuBuiltEvent message, ChitrioAdminSettings settings, ChPack pack)
    {
        if (message.Name != "Admin" || message.Root == null)
        {
            return;
        }

        try
        {
            var root = message.Root;
            // Country gate: India shops keep today's menu. Abroad the shop needs its own gateways (card, PayPal) and tax rates,
            // and the India-only module pages are not listed.
            var gate = pack.Get();

            if (settings.SimpleMenu)
            {
                var ids = string.IsNullOrWhiteSpace(settings.HiddenMenuIds)
                    ? DefaultHidden
                    : settings.HiddenMenuIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                foreach (var id in ids)
                {
                    if (!gate.IsIndia && id == "tax-providers") continue;
                    var node = root.SelectNodeById(id);
                    node?.Parent?.Remove(node);
                }

                var modules = root.SelectNodeById("modules");
                if (modules != null)
                {
                    foreach (var n in modules.Children.ToList())
                    {
                        var c = n.Value?.ControllerName;
                        if (c != null && !gate.IsIndia && (c.Equals("PayPal", StringComparison.OrdinalIgnoreCase) || c.Equals("Stripe", StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }
                        if (c != null && HiddenModuleControllers.Any(h => c.Equals(h, StringComparison.OrdinalIgnoreCase)))
                        {
                            modules.Remove(n);
                        }
                    }
                }

                // Drop group headers / separators left without items under them.
                foreach (var top in root.Children.ToList())
                {
                    TidySeparators(top);
                }
            }

            if (!gate.IsIndia)
            {
                var mods = root.SelectNodeById("modules");
                if (mods != null)
                {
                    foreach (var n in mods.Children.ToList())
                    {
                        var c = n.Value?.ControllerName ?? "";
                        bool off = (c.Equals("RazorpayAdmin", StringComparison.OrdinalIgnoreCase) && !gate.Razorpay)
                            || (c.Equals("CommerceAdmin", StringComparison.OrdinalIgnoreCase) && !gate.AnyIndiaCommerce)
                            || (c.Equals("ChitrioWaAdmin", StringComparison.OrdinalIgnoreCase) && !gate.WhatsAppOrder && !gate.WhatsAppOptIn);
                        if (off) mods.Remove(n);
                    }
                }
            }

            // Easy mode right after the dashboard.
            if (root.SelectNodeById("chitrio-easy") == null)
            {
                var easy = new MenuItem { Id = "chitrio-easy", Text = "Easy mode", ResKey = "Plugins.Chitrio.Admin.EasyMode", Icon = "store", Url = "/easy" };
                var dash = root.SelectNodeById("dashboard");
                var node = new TreeNode<MenuItem>(easy, "chitrio-easy");
                if (dash != null && dash.Parent != null)
                {
                    node.InsertAfter(dash);
                }
                else
                {
                    root.Prepend(node);
                }
            }
        }
        catch
        {
            // never break the admin menu
        }
    }

    private static void TidySeparators(TreeNode<MenuItem> parent)
    {
        var kids = parent.Children.ToList();
        for (int i = 0; i < kids.Count; i++)
        {
            var k = kids[i];
            if (k.HasChildren)
            {
                TidySeparators(k);
                continue;
            }

            if (k.Value?.IsGroupHeader == true)
            {
                // header followed by nothing or by another header -> remove
                var next = i + 1 < kids.Count ? kids[i + 1] : null;
                if (next == null || next.Value?.IsGroupHeader == true)
                {
                    parent.Remove(k);
                }
            }
        }
    }

    public void HandleEvent(DashboardLayoutBuiltEvent message)
    {
        try
        {
            var layout = message.Layout;
            if (layout == null || !string.Equals(layout.Id, "admin-dashboard", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            layout.ColumnCount = 12;
            layout.GridTemplateColumns = "repeat(12, minmax(0, 1fr))";
            layout.ColumnGap = "1rem";
            layout.RowGap = "1rem";

            // id -> (row, xs) and (md col, span), (lg col, span), (xxl col, span)
            var plan = new Dictionary<string, (int Row, int MdCol, int MdSpan, int LgCol, int LgSpan, int XlRow, int XlCol, int XlSpan)>(StringComparer.OrdinalIgnoreCase)
            {
                ["incomplete-orders"] = (0, 0, 12, 0, 6, 0, 0, 5),
                ["orders"] = (1, 0, 12, 6, 6, 0, 5, 7),
                ["latest-orders"] = (2, 0, 12, 0, 7, 1, 0, 7),
                ["bestsellers"] = (3, 0, 6, 7, 5, 1, 7, 5),
                ["top-customers"] = (3, 6, 6, 0, 5, 2, 0, 4),
                ["registered-customers"] = (4, 0, 12, 5, 7, 2, 4, 8),
                ["store-report"] = (5, 0, 12, 0, 12, 3, 0, 12),
            };

            var result = new List<DashboardWidgetInstance>();
            foreach (var w in layout.Widgets)
            {
                if (w.WidgetSystemName.Contains("NewsFeed", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!plan.TryGetValue(w.Id, out var p))
                {
                    result.Add(w);
                    continue;
                }

                // Rows for md/lg: bestsellers + top-customers share a row on md; on lg pairs are (0:inc+orders) (1:latest+best) (2:top+reg) (3:report)
                int lgRow = w.Id switch
                {
                    "incomplete-orders" or "orders" => 0,
                    "latest-orders" or "bestsellers" => 1,
                    "top-customers" or "registered-customers" => 2,
                    _ => 3
                };

                result.Add(w with
                {
                    Positions = new List<DashboardWidgetPosition>
                    {
                        At(DashboardBreakpoint.Xs, 0, p.Row, 12),
                        At(DashboardBreakpoint.Md, p.MdCol, p.Row, p.MdSpan),
                        At(DashboardBreakpoint.Lg, p.LgCol, lgRow, p.LgSpan),
                        At(DashboardBreakpoint.Xxl, p.XlCol, p.XlRow, p.XlSpan),
                    }
                });
            }

            layout.Widgets = result;
        }
        catch
        {
            // keep the stock layout
        }
    }

    private static DashboardWidgetPosition At(DashboardBreakpoint bp, int col, int row, int span)
        => new() { Breakpoint = bp, Column = col, Row = row, Size = new DashboardWidgetSize(span, 1) };
}
