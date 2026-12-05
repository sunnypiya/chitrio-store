using Smartstore.Core.Configuration;

namespace Chitrio.Login.Settings;

/// <summary>
/// Shopper login through the central Chitrio login broker. Nothing shows until <see cref="PublicKeys"/> is set: the shop
/// holds ONLY the broker's public key, so a copy of this database can never mint a login.
/// </summary>
public class ChitrioLoginSettings : ISettings
{
    /// <summary>Master switch for the buttons on this shop.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The broker's base URL (no trailing slash).</summary>
    public string BrokerUrl { get; set; } = "https://chitrio.com";

    /// <summary>The "iss" the broker signs with.</summary>
    public string Issuer { get; set; } = "https://chitrio.com";

    /// <summary>The broker's public key(s), base64 SubjectPublicKeyInfo (P-256). Two during a key rotation (comma or new line).</summary>
    public string PublicKeys { get; set; }

    public bool GoogleEnabled { get; set; } = true;
    public bool OtpEnabled { get; set; } = true;

    /// <summary>Ask the broker which methods are switched on (cached 5 minutes; unreachable = buttons hidden).</summary>
    public bool CheckBrokerStatus { get; set; } = true;

    public bool ShowOnLogin { get; set; } = true;
    public bool ShowOnRegister { get; set; } = true;
    public bool ShowOnCheckout { get; set; } = true;

    /// <summary>ISO country the phone field starts on (the dial code is picked from it), e.g. IN.</summary>
    public string DefaultCountry { get; set; } = "IN";

    /// <summary>Owner sign-in from the Chitrio app ("Open admin", /chitrio/sso): single-use links checked with the same public key(s).</summary>
    public bool OwnerSsoEnabled { get; set; } = true;
}
