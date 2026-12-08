using Smartstore.Core.Configuration;

namespace Chitrio.WhatsApp.Settings;

/// <summary>Per-store settings. API URL + key default to the Chitrio AI module's (same Chitrio account).</summary>
public class ChitrioWaSettings : ISettings
{
    /// <summary>Master switch. Off = nothing is reported to Chitrio.</summary>
    public bool Enabled { get; set; }
    /// <summary>Orders placed before this moment are never reported (no blast of old orders when switched on).</summary>
    public DateTime? ActiveSinceUtc { get; set; }

    /// <summary>Blank = the Chitrio AI module's API URL / key.</summary>
    public string ApiBaseUrl { get; set; }
    public string ApiKey { get; set; }

    /// <summary>The owner's WhatsApp number. Blank = the number saved in the owner's Chitrio account.</summary>
    public string OwnerPhone { get; set; }
    public bool OwnerAlerts { get; set; } = true;
    public bool BuyerUpdates { get; set; } = true;
    /// <summary>hi or en: the language of the owner's alerts.</summary>
    public string OwnerLanguage { get; set; } = "hi";

    public bool CartReminder { get; set; }
    public int CartFirstHours { get; set; } = 1;
    public int CartSecondHours { get; set; } = 24;
    /// <summary>Optional discount code for the second reminder (create it under Promotions first).</summary>
    public string CartCoupon { get; set; }

    /// <summary>COD shield: ask risky COD buyers to confirm on the shop's own WhatsApp (Confirm / Cancel buttons).</summary>
    public bool CodConfirmMessages { get; set; } = true;
    /// <summary>true = the COD messages are only written to the order notes (test mode), nothing goes to Chitrio or WhatsApp.
    /// Stays true until the COD templates are approved in the shop's WhatsApp account.</summary>
    public bool CodConfirmDryRun { get; set; } = true;

    /// <summary>The WhatsApp updates box at checkout starts ticked. Off by default: consent must be the buyer's own tick.</summary>
    public bool OptInPreChecked { get; set; }

    /// <summary>
    /// "Answer customer questions on WhatsApp from my catalogue (AI)". Off by default. On = the shop's products and the
    /// facts below are sent to Chitrio (POST catalog), which answers buyers only from them and asks the owner when unsure.
    /// </summary>
    public bool AiReplies { get; set; }
    /// <summary>Optional free text, e.g. "Mon to Sat, 10 am to 8 pm". Sent as the "hours" fact only when filled.</summary>
    public string ShopHours { get; set; }

    /// <summary>Signs the one-tap links (owner order page, buyer tracking page, cart link). Made at install, never shown.</summary>
    public string LinkSecret { get; set; }
}
