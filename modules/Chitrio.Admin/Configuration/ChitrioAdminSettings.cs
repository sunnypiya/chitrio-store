using Smartstore.Core.Configuration;

namespace Chitrio.Admin.Settings;

/// <summary>Admin look switches. All are safe to turn off from "All settings" (ChitrioAdminSettings.*).</summary>
public class ChitrioAdminSettings : ISettings
{
    /// <summary>Chitrio logo, colours, fonts, favicon and the phone app shell in /admin.</summary>
    public bool BrandingEnabled { get; set; } = true;

    /// <summary>Hide admin menu entries a small Indian shop does not need (see <see cref="HiddenMenuIds"/>).</summary>
    public bool SimpleMenu { get; set; } = true;

    /// <summary>Comma separated admin menu ids to hide when <see cref="SimpleMenu"/> is on. Empty = built-in list.</summary>
    public string HiddenMenuIds { get; set; }

    /// <summary>People who only have the Shop Owner role are sent from /admin to Easy mode (/easy).</summary>
    public bool ShopOwnerToEasy { get; set; } = true;

    /// <summary>Public source code of this shop software (AGPL-3.0), shown on the About page.</summary>
    public string SourceCodeUrl { get; set; } = "https://github.com/sunnypiya/chitrio-store";

    /// <summary>Version of the admin wording last written to the database (internal).</summary>
    public int TextsVersion { get; set; }

    /// <summary>Country the admin wording was last written for (internal; empty = IN).</summary>
    public string TextsCountry { get; set; }
}
