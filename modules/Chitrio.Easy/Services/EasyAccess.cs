using Chitrio.Easy.Models;
using Microsoft.AspNetCore.Http;
using Smartstore.Core.Security;

namespace Chitrio.Easy.Services;

/// <summary>
/// What the signed-in person may do in Easy mode. Every Easy page needs "chitrioeasy"; on top of that each action needs
/// the matching core permission of the person's roles (product read/create/update/delete, order read/update, settings),
/// so a counter role with Easy + orders only cannot change prices, stock or products. Shop Owners get the same core
/// permissions from <see cref="EasyOwnerGrants"/>, so owners and administrators can do everything as before.
/// </summary>
public sealed class EasyCan
{
    public bool OrderRead { get; init; } = true;
    public bool OrderUpdate { get; init; } = true;
    public bool ProductRead { get; init; } = true;
    public bool ProductUpdate { get; init; } = true;
    public bool ProductCreate { get; init; } = true;
    public bool ProductDelete { get; init; } = true;
    public bool Settings { get; init; } = true;

    /// <summary>Everything allowed (the old behaviour; used when a page model is built outside the gate).</summary>
    public static readonly EasyCan All = new();

    /// <summary>Import adds new products and changes existing ones.</summary>
    public bool Import => ProductCreate && ProductUpdate;
}

public static class EasyAccess
{
    public const string ProductRead = Permissions.Catalog.Product.Read;
    public const string ProductUpdate = Permissions.Catalog.Product.Update;
    public const string ProductCreate = Permissions.Catalog.Product.Create;
    public const string ProductDelete = Permissions.Catalog.Product.Delete;
    public const string OrderRead = Permissions.Order.Read;
    public const string OrderUpdate = Permissions.Order.Update;
    /// <summary>"My shop" save (shop name, phone, WhatsApp, open/closed, daily summary).</summary>
    public const string Settings = Permissions.Configuration.Setting.Update;

    private static readonly string[] None = Array.Empty<string>();

    // action name -> core permissions it needs (all of them). Actions not listed need only "chitrioeasy".
    private static readonly Dictionary<string, string[]> EasyActions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Orders"] = new[] { OrderRead },
        ["OrderDetail"] = new[] { OrderRead },
        ["Next"] = new[] { OrderUpdate },
        ["Cancel"] = new[] { OrderUpdate },
        ["Products"] = new[] { ProductRead },
        ["Stock"] = new[] { ProductUpdate },
        ["NewProduct"] = new[] { ProductCreate },
        ["EditProduct"] = new[] { ProductUpdate },
        // ["SaveProduct"]: create or update, decided from the posted form (see Required).
    };

    private static readonly Dictionary<string, string[]> CatalogActions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tools"] = new[] { ProductRead },
        ["ToolsSave"] = new[] { ProductUpdate },
        ["Variants"] = new[] { ProductUpdate },
        ["SaveOptions"] = new[] { ProductUpdate },
        ["SaveVariants"] = new[] { ProductUpdate },
        ["Copy"] = new[] { ProductCreate },
        ["Delete"] = new[] { ProductDelete },
        ["Trash"] = new[] { ProductDelete },
        ["Restore"] = new[] { ProductDelete },
        ["Import"] = new[] { ProductCreate, ProductUpdate },
        ["Template"] = new[] { ProductCreate, ProductUpdate },
        ["ImportPreview"] = new[] { ProductCreate, ProductUpdate },
        ["ImportApply"] = new[] { ProductCreate, ProductUpdate },
        ["Photos"] = new[] { ProductCreate },
        ["PhotoAdd"] = new[] { ProductCreate },
        ["PhotosPublish"] = new[] { ProductCreate },
        ["PhotoDiscard"] = new[] { ProductCreate },
        ["Match"] = new[] { ProductRead },
        ["Find"] = new[] { ProductRead },
        ["Search"] = new[] { ProductRead },
        ["Scan"] = new[] { ProductRead },
        ["Count"] = new[] { ProductUpdate },
        ["SetCode"] = new[] { ProductUpdate },
        ["Bulk"] = new[] { ProductUpdate },
        // ["BulkApply"], ["BulkUndo"]: update, plus delete for "delete" (see Required).
    };

    /// <summary>
    /// Core permissions an Easy action needs. <paramref name="args"/> = the bound action arguments
    /// (decides "new product" vs "edit product", and bulk delete); <paramref name="isPost"/> = the request is a POST.
    /// </summary>
    public static string[] Required(bool catalog, string action, IDictionary<string, object> args, bool isPost)
    {
        action ??= "";
        if (!catalog && action.Equals("SaveProduct", StringComparison.OrdinalIgnoreCase))
        {
            var form = args != null && args.TryGetValue("form", out var f) ? f as ProductEditModel : null;
            // Editing an existing product, or merging into one, changes it; anything else creates a product.
            return form != null && (form.Id > 0 || form.MergeInto > 0) ? new[] { ProductUpdate } : new[] { ProductCreate };
        }
        if (!catalog && action.Equals("Shop", StringComparison.OrdinalIgnoreCase))
        {
            // GET shows the page (language, log out, shop link); only saving needs the settings permission.
            return isPost ? new[] { Settings } : None;
        }
        if (catalog && action.Equals("BulkApply", StringComparison.OrdinalIgnoreCase))
        {
            var what = args != null && args.TryGetValue("what", out var w) ? w as string : null;
            return what == "delete" ? new[] { ProductUpdate, ProductDelete } : new[] { ProductUpdate };
        }
        if (catalog && action.Equals("BulkUndo", StringComparison.OrdinalIgnoreCase))
        {
            var token = args != null && args.TryGetValue("token", out var t) ? t as string : null;
            return token != null && token.StartsWith("del:", StringComparison.Ordinal) ? new[] { ProductUpdate, ProductDelete } : new[] { ProductUpdate };
        }
        var map = catalog ? CatalogActions : EasyActions;
        return map.TryGetValue(action, out var p) ? p : None;
    }

    /// <summary>The permission flags of the current person (once per request).</summary>
    public static async Task<EasyCan> LoadAsync(HttpContext http, IPermissionService permissions)
    {
        const string key = "chitrio.easy.can";
        if (http?.Items[key] is EasyCan cached) return cached;
        var can = new EasyCan
        {
            OrderRead = await permissions.AuthorizeAsync(OrderRead),
            OrderUpdate = await permissions.AuthorizeAsync(OrderUpdate),
            ProductRead = await permissions.AuthorizeAsync(ProductRead),
            ProductUpdate = await permissions.AuthorizeAsync(ProductUpdate),
            ProductCreate = await permissions.AuthorizeAsync(ProductCreate),
            ProductDelete = await permissions.AuthorizeAsync(ProductDelete),
            Settings = await permissions.AuthorizeAsync(Settings),
        };
        if (http != null) http.Items[key] = can;
        return can;
    }

    /// <summary>True when every permission in <paramref name="required"/> is granted.</summary>
    public static async Task<bool> AllowedAsync(IPermissionService permissions, string[] required)
    {
        foreach (var p in required)
        {
            if (!await permissions.AuthorizeAsync(p)) return false;
        }
        return true;
    }

    /// <summary>Where a refused request goes back to: the page it came from inside Easy, else the Easy home.</summary>
    public static string BackUrl(HttpRequest req)
    {
        if (HttpMethods.IsPost(req.Method))
        {
            var r = req.Headers.Referer.ToString();
            if (Uri.TryCreate(r, UriKind.Absolute, out var u) && u.Host == req.Host.Host
                && u.AbsolutePath.StartsWith("/easy", StringComparison.OrdinalIgnoreCase) && !u.AbsolutePath.StartsWith("//"))
            {
                return u.PathAndQuery;
            }
        }
        return "/easy";
    }
}
