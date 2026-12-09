using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Common;
using Smartstore.Core.Data;
using Smartstore.Core.DataExchange;
using Smartstore.Core.DataExchange.Export;
using Smartstore.Engine.Modularity;

namespace Chitrio.Easy.Exports;

/// <summary>
/// Order bookings as an Excel file with personal data MASKED, always (name, mobile, email). Never writes street, village,
/// city, zip, Aadhaar, IP or any address line. Writes the xlsx itself (minimal SpreadsheetML in a zip, no extra package).
/// </summary>
[SystemName(SystemNameValue)]
[FriendlyName("Bookings Excel (masked)")]
[Order(10)]
public class OrderXlsxMaskedExportProvider : ExportProviderBase
{
    public const string SystemNameValue = "Exports.ChitrioOrderXlsxMasked";

    internal static readonly string[] Headers =
    [
        "Order number", "Order date (IST)", "Status", "Payment status", "Kisan ID", "Farmer name (masked)",
        "Mobile (masked)", "Email (masked)", "Products (qty)", "Total", "Pickup date / slot"
    ];

    private readonly SmartDbContext _db;

    public OrderXlsxMaskedExportProvider(SmartDbContext db) => _db = db;

    public override ExportEntityType EntityType => ExportEntityType.Order;

    public override string FileExtension => "XLSX";

    protected override async Task ExportAsync(ExportExecuteContext context, CancellationToken cancelToken)
    {
        var rows = new List<string[]>();
        while (context.Abort == DataExchangeAbortion.None && await context.DataSegmenter.ReadNextSegmentAsync())
        {
            var segment = await context.DataSegmenter.GetCurrentSegmentAsync();
            int[] ids = [.. segment.Select(x => (int)x.Id)];
            var orders = await _db.Orders
                .AsNoTracking()
                .AsSplitQuery()
                .Include(x => x.Customer)
                .Include(x => x.BillingAddress)
                .Include(x => x.ShippingAddress)
                .Include(x => x.OrderItems).ThenInclude(x => x.Product)
                .Where(x => ids.Contains(x.Id))
                .ToListAsync(cancelToken);

            foreach (var o in orders.OrderBy(x => x.Id))
            {
                if (context.Abort != DataExchangeAbortion.None) break;
                try
                {
                    rows.Add(Row(o));
                    ++context.RecordsSucceeded;
                }
                catch (Exception ex)
                {
                    context.RecordException(ex, o.Id);
                }
            }
        }

        XlsxWriter.Write(context.DataStream, "Bookings", Headers, rows);
    }

    internal static string[] Row(Order o)
    {
        var b = o.BillingAddress;
        var s = o.ShippingAddress;
        var name = Join(b?.FirstName, b?.LastName).NullEmpty() ?? o.Customer?.FullName.NullEmpty() ?? Join(o.Customer?.FirstName, o.Customer?.LastName);
        var phone = b?.PhoneNumber.NullEmpty() ?? s?.PhoneNumber.NullEmpty();
        var email = b?.Email.NullEmpty() ?? o.Customer?.Email;
        var items = string.Join("; ", o.OrderItems.OrderBy(x => x.Id).Select(x => $"{x.Product?.Name ?? ("#" + x.ProductId)} x {x.Quantity}"));

        return
        [
            o.GetOrderNumber(),
            ToIst(o.CreatedOnUtc).ToString("yyyy-MM-dd HH:mm"),
            o.OrderStatus.ToString(),
            o.PaymentStatus.ToString(),
            o.Customer?.CustomerNumber?.Trim() ?? string.Empty,
            EasyMask.Name(name),
            EasyMask.Mobile(phone),
            EasyMask.Email(email),
            items,
            o.OrderTotal.ToString("0.00", CultureInfo.InvariantCulture),
            PickupSlot(o.CheckoutAttributeDescription)
        ];
    }

    static string Join(string a, string b) => string.Join(' ', new[] { a, b }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));

    static readonly Regex PickupName = new(@"pickup|pick-up|pick up|slot|date|time|पिक|तारीख|दिनांक|स्लॉट|समय", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Only checkout-attribute lines whose NAME is about pickup date/slot (never e.g. a village/address attribute).</summary>
    internal static string PickupSlot(string checkoutAttributeDescription)
    {
        if (string.IsNullOrWhiteSpace(checkoutAttributeDescription)) return string.Empty;
        var lines = Regex.Split(checkoutAttributeDescription, @"<br\s*/?>", RegexOptions.IgnoreCase)
            .Select(x => System.Net.WebUtility.HtmlDecode(Regex.Replace(x, "<[^>]+>", string.Empty)).Trim())
            .Where(x => x.Length > 0);
        var keep = new List<string>();
        foreach (var line in lines)
        {
            var i = line.IndexOf(':');
            if (i > 0 && PickupName.IsMatch(line[..i]) && !Regex.IsMatch(line[..i], "village|gaon|गाँव|गांव|address|पता|street|aadhaar|आधार", RegexOptions.IgnoreCase))
                keep.Add(line);
        }
        return string.Join("; ", keep);
    }

    static TimeZoneInfo _ist;
    internal static DateTime ToIst(DateTime utc)
    {
        if (_ist == null)
        {
            try { _ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"); }
            catch
            {
                try { _ist = TimeZoneInfo.FindSystemTimeZoneById("India Standard Time"); }
                catch { _ist = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromMinutes(330), "IST", "IST"); }
            }
        }
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _ist);
    }
}

/// <summary>Masking for exports. Always applied, whatever the value looks like.</summary>
public static class EasyMask
{
    /// <summary>Every word = its first letter + "***" (length hidden). "Ram Kumar" -> "R*** K***".</summary>
    public static string Name(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var words = name.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(w => FirstTextElement(w) + "***"));
    }

    /// <summary>"xxxxxxxx" + last 2 digits. Fewer than 2 digits -> "xxxxxxxx" only.</summary>
    public static string Mobile(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        return "xxxxxxxx" + (digits.Length >= 2 ? digits[^2..] : string.Empty);
    }

    /// <summary>first char + "***@" + domain. No "@" -> first char + "***".</summary>
    public static string Email(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return string.Empty;
        email = email.Trim();
        var at = email.LastIndexOf('@');
        var first = FirstTextElement(email);
        return at > 0 ? first + "***@" + email[(at + 1)..] : first + "***";
    }

    static string FirstTextElement(string s)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        return e.MoveNext() ? (string)e.Current : string.Empty;
    }
}

/// <summary>Minimal xlsx (Office Open XML SpreadsheetML): one sheet, inline strings, bold header row.</summary>
internal static class XlsxWriter
{
    const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static void Write(Stream output, string sheetName, IList<string> headers, IEnumerable<string[]> rows)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Entry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
            "</Types>");
        Entry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        Entry(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
            "</Relationships>");
        Entry(zip, "xl/workbook.xml",
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"{Ns}\" xmlns:r=\"{RelNs}\">" +
            $"<sheets><sheet name=\"{SecurityElementEscape(sheetName)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        Entry(zip, "xl/styles.xml",
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"{Ns}\">" +
            "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs>" +
            "</styleSheet>");

        var sheet = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
        using var s = sheet.Open();
        using var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        w.WriteStartDocument(true);
        w.WriteStartElement("worksheet", Ns);
        w.WriteStartElement("sheetData", Ns);
        var r = 1;
        WriteRow(w, r++, headers, 1);
        foreach (var row in rows) WriteRow(w, r++, row, 0);
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    static void WriteRow(XmlWriter w, int r, IList<string> cells, int style)
    {
        w.WriteStartElement("row", Ns);
        w.WriteAttributeString("r", r.ToString(CultureInfo.InvariantCulture));
        for (var c = 0; c < cells.Count; c++)
        {
            w.WriteStartElement("c", Ns);
            w.WriteAttributeString("r", Col(c) + r.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("t", "inlineStr");
            if (style > 0) w.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
            w.WriteStartElement("is", Ns);
            w.WriteStartElement("t", Ns);
            w.WriteAttributeString("xml", "space", null, "preserve");
            w.WriteString(Clean(cells[c]));
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    static string Col(int i) { var s = string.Empty; i++; while (i > 0) { var m = (i - 1) % 26; s = (char)('A' + m) + s; i = (i - 1) / 26; } return s; }

    // XML 1.0 forbids most control characters; also defuse spreadsheet formula injection (=, +, -, @ at the start).
    static string Clean(string v)
    {
        if (string.IsNullOrEmpty(v)) return string.Empty;
        var sb = new StringBuilder(v.Length);
        foreach (var ch in v) if (ch == '\t' || ch == '\n' || ch == '\r' || ch >= 0x20) sb.Append(ch);
        var s = sb.ToString();
        return s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0 ? "'" + s : s;
    }

    static string SecurityElementEscape(string s) => System.Security.SecurityElement.Escape(s);

    static void Entry(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var st = e.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content);
        st.Write(bytes, 0, bytes.Length);
    }
}
