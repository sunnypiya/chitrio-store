namespace Chitrio.Easy.Services;

/// <summary>Numbers of one shop day (India time), used by the home page and the 9 pm summary.</summary>
public class EasyDay
{
    public string ShopName { get; set; }
    public DateTime DateIst { get; set; }
    public int Orders { get; set; }
    public decimal Sales { get; set; }
    public int NewOrders { get; set; }
    public int ToShip { get; set; }
    public int OnTheWay { get; set; }
    public List<(string Name, int Qty)> LowStock { get; set; } = new();
    public int OutOfStock { get; set; }
    public string AppUrl { get; set; }
    /// <summary>COD shield, today: risky COD orders confirmed by the buyer / stopped before dispatch.</summary>
    public int CodConfirmed { get; set; }
    public int CodStopped { get; set; }

    public int Waiting => NewOrders + ToShip;
}

/// <summary>
/// The daily 9 pm WhatsApp summary text. Built here so the owner app and the message always agree;
/// Chitrio pulls it from /easy/summary.json and sends it (the store never sends messages itself).
/// </summary>
public static class EasySummary
{
    public static string Text(string lang, EasyDay d) => Text(lang, d, null, true);

    /// <summary>Country-aware: <paramref name="money"/> formats in the shop currency, <paramref name="whatsApp"/> false = no WhatsApp tip.</summary>
    public static string Text(string lang, EasyDay d, Func<decimal, string> money, bool whatsApp)
    {
        money ??= EasyOrderFlow.Money;
        bool hi = EasyText.Norm(lang) == EasyText.Hindi;
        var date = d.DateIst.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        var lines = new List<string>();
        lines.Add(hi ? $"*{d.ShopName}*: आज का हिसाब ({date})" : $"*{d.ShopName}*: today's summary ({date})");
        lines.Add(hi
            ? $"ऑर्डर: {d.Orders}   बिक्री: {money(d.Sales)}"
            : $"Orders: {d.Orders}   Sales: {money(d.Sales)}");
        if (d.Orders == 0)
        {
            lines.Add(hi ? "आज कोई ऑर्डर नहीं आया. दुकान का लिंक WhatsApp स्टेटस पर लगाएँ." : whatsApp ? "No orders today. Put your shop link on your WhatsApp status." : "No orders today. Share your shop link with your customers.");
        }
        if (d.Waiting > 0)
        {
            lines.Add(hi
                ? $"आपका काम बाकी: {d.NewOrders} नए, {d.ToShip} भेजने हैं"
                : $"Waiting for you: {d.NewOrders} new, {d.ToShip} to send");
        }
        if (d.CodConfirmed + d.CodStopped > 0)
        {
            lines.Add(hi
                ? $"COD सुरक्षा: {d.CodConfirmed} जोखिम वाले ऑर्डर पक्के, {d.CodStopped} रोके"
                : $"COD saved: {d.CodConfirmed} risky orders confirmed, {d.CodStopped} stopped");
        }
        if (d.LowStock.Count > 0)
        {
            var items = string.Join(", ", d.LowStock.Take(5).Select(x => $"{x.Name} ({x.Qty})"));
            lines.Add(hi ? $"स्टॉक कम: {items}" : $"Low stock: {items}");
        }
        if (d.OutOfStock > 0)
        {
            lines.Add(hi ? $"स्टॉक खत्म: {d.OutOfStock} प्रोडक्ट" : $"Out of stock: {d.OutOfStock} products");
        }
        if (d.AppUrl.HasValue())
        {
            lines.Add(hi ? $"दुकान ऐप खोलें: {d.AppUrl}" : $"Open your shop app: {d.AppUrl}");
        }
        return string.Join("\n", lines);
    }
}
