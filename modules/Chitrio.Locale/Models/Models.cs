using Chitrio.Locale.Core;

namespace Chitrio.Locale.Models;

public class LocalePage
{
    public string ShopName { get; set; }
    public string Title { get; set; }
    public string Back { get; set; } = "/chitrio/locale";
    public string Flash { get; set; }
    public bool FlashBad { get; set; }
    public CountryPack Pack { get; set; }
    public string CountryName { get; set; }
    public string CurrencyCode { get; set; }
    public bool HasEasy { get; set; }
    public bool India => Pack == null;
}

public class HomeModel : LocalePage
{
    public int TaxRows { get; set; }
    public string ShippingLine { get; set; }
    public bool EmailReady { get; set; }
}

public class TaxLine { public int Id { get; set; } public string Place { get; set; } public decimal Rate { get; set; } }
public class TaxModel : LocalePage
{
    public List<TaxLine> Lines { get; set; } = new();
    public List<(int Id, string Name)> States { get; set; } = new();
    public string StateLabel { get; set; } = "State";
    public bool Inclusive { get; set; }
    /// <summary>True when one rate covers the whole country (UAE).</summary>
    public bool OneRate { get; set; }
    public string Example { get; set; }
}

public class ShippingModel : LocalePage
{
    public string StandardName { get; set; }
    public decimal FlatRate { get; set; }
    public decimal FreeAbove { get; set; }
    public bool Pickup { get; set; }
    public string PickupName { get; set; }
    public bool ByWeight { get; set; }
    public string WeightUnit { get; set; }
    public List<WeightBand> Bands { get; set; } = new();
}

public class MailLine { public string Subject { get; set; } public string To { get; set; } public DateTime Created { get; set; } public bool Sent { get; set; } public int Tries { get; set; } }
public class EmailModel : LocalePage
{
    public string Host { get; set; }
    public int Port { get; set; } = 587;
    public string Username { get; set; }
    public bool HasPassword { get; set; }
    public string FromAddress { get; set; }
    public string FromName { get; set; }
    public string AlertTo { get; set; }
    public bool Ready { get; set; }
    public List<MailLine> Recent { get; set; } = new();
    public int Waiting { get; set; }
}
