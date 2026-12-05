using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Chitrio.Easy.Services;

/// <summary>
/// Pure catalog helpers (no database): name matching, the simple spreadsheet format, the WhatsApp/text list parser,
/// option presets and SKU making. Kept free of EF so it can be unit tested.
/// </summary>
public static class CatalogCore
{
    // ------------------------------------------------------------------------------------------ names --

    /// <summary>"Kaju  Katli (500 g)!" -> "kaju katli 500g". Letters/digits of any script, single spaces, units glued.</summary>
    public static string NormName(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var t = s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(t.Length);
        foreach (var ch in t)
        {
            var cat = char.GetUnicodeCategory(ch);
            bool keep = char.IsLetterOrDigit(ch) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            sb.Append(keep ? ch : ' ');
        }
        var r = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        r = Regex.Replace(r, @"(\d)\s+(g|gm|gms|gram|grams|kg|kgs|ml|l|ltr|pc|pcs)\b", "$1$2");
        return r;
    }

    public static string NormCode(string s) => string.IsNullOrWhiteSpace(s) ? "" : Regex.Replace(s.Trim(), @"\s+", "").ToUpperInvariant();

    /// <summary>"250 gm" / "250g" / "0.25 kg" -> "250g"; "1 kg"/"1000g" -> "1kg". Anything else is returned trimmed.</summary>
    public static string NormWeight(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var m = Regex.Match(s.Trim().ToLowerInvariant(), @"^(\d+(?:[.,]\d+)?)\s*(g|gm|gms|gram|grams|kg|kgs|kilo|ml|l|ltr|litre|liter)$");
        if (!m.Success) return s.Trim();
        var n = decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var u = m.Groups[2].Value;
        bool liquid = u is "ml" or "l" or "ltr" or "litre" or "liter";
        decimal small = u is "kg" or "kgs" or "kilo" or "l" or "ltr" or "litre" or "liter" ? n * 1000 : n;
        if (small >= 1000 && small % 1000 == 0) return (small / 1000).ToString("0.##", CultureInfo.InvariantCulture) + (liquid ? "L" : "kg");
        if (small >= 1000) return (small / 1000).ToString("0.###", CultureInfo.InvariantCulture) + (liquid ? "L" : "kg");
        return small.ToString("0.##", CultureInfo.InvariantCulture) + (liquid ? "ml" : "g");
    }

    /// <summary>Grams (or ml) for sorting weight chips; null when not a weight.</summary>
    public static decimal? WeightOrder(string s)
    {
        var w = NormWeight(s);
        var m = Regex.Match(w, @"^(\d+(?:\.\d+)?)(g|kg|ml|L)$");
        if (!m.Success) return null;
        var n = decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return m.Groups[2].Value is "kg" or "L" ? n * 1000 : n;
    }

    // ------------------------------------------------------------------------------------------ options --

    public const string OptSize = "Size", OptColour = "Colour", OptWeight = "Weight";

    public static readonly string[] SizePreset = { "XS", "S", "M", "L", "XL", "XXL", "3XL", "Free Size" };
    public static readonly string[] KidsSizePreset = { "0-1Y", "1-2Y", "2-3Y", "3-4Y", "4-5Y", "6-7Y", "8-9Y", "10-11Y" };
    public static readonly string[] ShoeSizePreset = { "5", "6", "7", "8", "9", "10", "11" };
    public static readonly string[] WeightPreset = { "100g", "250g", "500g", "1kg", "2kg", "5kg" };

    /// <summary>Common Indian shop colour names with a swatch. Hindi aliases map to the same colour.</summary>
    public static readonly (string Name, string Hex, string Hi)[] Colours =
    {
        ("Red", "#d32f2f", "लाल"), ("Maroon", "#7b1f2b", "मैरून"), ("Pink", "#ec6ea6", "गुलाबी"), ("Orange", "#f57c00", "नारंगी"),
        ("Yellow", "#f6c700", "पीला"), ("Mustard", "#d4a017", "सरसों"), ("Green", "#2e7d32", "हरा"), ("Mint", "#98e0c0", "मिंट"),
        ("Blue", "#1e66d0", "नीला"), ("Navy", "#1b2a4a", "नेवी"), ("Sky Blue", "#7cc4f0", "आसमानी"), ("Purple", "#6a3d9a", "बैंगनी"),
        ("Black", "#111111", "काला"), ("White", "#ffffff", "सफ़ेद"), ("Grey", "#9e9e9e", "स्लेटी"), ("Beige", "#e8d8b8", "बेज"),
        ("Brown", "#6d4c41", "भूरा"), ("Cream", "#f7efd8", "क्रीम"), ("Gold", "#c9a227", "सुनहरा"), ("Silver", "#c0c0c0", "चाँदी"),
        ("Peach", "#f9c4a5", "पीच"), ("Wine", "#5e1224", "वाइन"), ("Teal", "#00897b", "टील"), ("Multicolour", "", "रंग-बिरंगा"),
    };

    public static string ColourHex(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim();
        foreach (var c in Colours)
        {
            if (string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase) || c.Hi == n) return c.Hex.NullEmpty();
        }
        if (string.Equals(n, "gray", StringComparison.OrdinalIgnoreCase)) return "#9e9e9e";
        if (string.Equals(n, "color", StringComparison.OrdinalIgnoreCase)) return null;
        return Regex.IsMatch(n, "^#[0-9a-fA-F]{6}$") ? n.ToLowerInvariant() : null;
    }

    /// <summary>English colour name for a Hindi alias, so "लाल" and "Red" become one option value.</summary>
    public static string CanonColour(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var n = name.Trim();
        foreach (var c in Colours)
        {
            if (c.Hi == n || string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase)) return c.Name;
        }
        return n.Length > 1 ? char.ToUpperInvariant(n[0]) + n[1..] : n.ToUpperInvariant();
    }

    public static string CanonSize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var t = s.Trim();
        var u = t.ToUpperInvariant();
        if (u is "FREE" or "FREESIZE" or "FREE SIZE" or "FS") return "Free Size";
        if (Regex.IsMatch(u, @"^(X{0,3}S|M|X{0,3}L|\dXL)$")) return u;
        if (u == "XXXL") return "3XL";
        return t;
    }

    /// <summary>Sort values the way a shop expects: XS..3XL, 250g..1kg, numbers, then as typed.</summary>
    public static int ValueRank(string optionName, string value, int typedIndex)
    {
        var i = Array.FindIndex(SizePreset, x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) return i;
        var w = WeightOrder(value);
        if (w.HasValue) return (int)Math.Min(w.Value, 1_000_000);
        if (int.TryParse(value, out var n)) return n;
        return 10_000 + typedIndex;
    }

    // ------------------------------------------------------------------------------------------ SKU --

    /// <summary>"Kaju Katli" + ["500g"] -> "KAJU-KATLI-500G". ASCII only; Hindi names fall back to P{id}.</summary>
    public static string MakeSku(string name, IEnumerable<string> values, int productId = 0)
    {
        static string Part(string s)
        {
            var a = Regex.Replace((s ?? "").ToUpperInvariant().Normalize(NormalizationForm.FormD), @"[^A-Z0-9]+", "-").Trim('-');
            return a;
        }
        var head = Part(name);
        if (head.Length > 18) head = head[..18].TrimEnd('-');
        if (head.Length < 2) head = productId > 0 ? "P" + productId : "ITEM";
        var tail = string.Join("-", (values ?? Enumerable.Empty<string>()).Select(Part).Where(x => x.Length > 0));
        return (tail.Length > 0 ? head + "-" + tail : head).Truncate(60);
    }

    // ------------------------------------------------------------------------------------------ prices --

    public static bool TryMoney(string s, out decimal v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = Regex.Replace(s, @"(?i)(rs\.?|inr|₹|/-|\s)", "").Replace(",", "");
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out v) && v >= 0;
    }

    public static bool TryInt(string s, out int v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = Regex.Replace(s, @"(?i)(pcs|pc|pieces|piece|nos|qty|units?|\s)", "").Replace(",", "");
        if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 && d < 10_000_000 && d == Math.Floor(d))
        {
            v = (int)d;
            return true;
        }
        return false;
    }

    /// <summary>Bulk price change. Whole rupees when the old price was whole (shops do not like 89.47).</summary>
    public static decimal ApplyPriceChange(decimal old, string mode, decimal amount)
    {
        decimal n = mode switch
        {
            "pct" => old * (1 + amount / 100m),
            "add" => old + amount,
            "set" => amount,
            _ => old
        };
        if (n < 0) n = 0;
        return old == Math.Floor(old) || mode == "set" && amount == Math.Floor(amount) ? Math.Round(n, 0, MidpointRounding.AwayFromZero) : Math.Round(n, 2);
    }

    // ------------------------------------------------------------------------------------------ sheet --

    /// <summary>Column keys of the simple sheet. Headers are matched in English, Hindi and common words.</summary>
    public static readonly (string Key, string En, string Hi, string[] Also)[] Columns =
    {
        ("name", "Name", "नाम", new[] { "product", "product name", "item", "item name", "title", "प्रोडक्ट", "सामान", "naam" }),
        ("price", "Price", "दाम", new[] { "selling price", "sale price", "rate", "sp", "price inr", "price rs", "कीमत", "रेट", "daam" }),
        ("mrp", "MRP", "MRP", new[] { "compare price", "old price", "max retail price", "list price" }),
        ("stock", "Stock", "स्टॉक", new[] { "qty", "quantity", "inventory", "pcs", "pieces", "मात्रा", "कितने" }),
        ("category", "Category", "कैटेगरी", new[] { "type", "department", "section", "श्रेणी" }),
        ("sku", "SKU", "SKU", new[] { "item code", "code", "product code", "article", "style code" }),
        ("barcode", "Barcode", "बारकोड", new[] { "gtin", "ean", "upc", "bar code" }),
        ("group", "Group", "ग्रुप", new[] { "parent", "group id", "variant group", "style" }),
        ("size", "Size", "साइज़", new[] { "साइज", "नाप" }),
        ("colour", "Colour", "रंग", new[] { "color", "colour name", "shade" }),
        ("weight", "Weight", "वज़न", new[] { "वजन", "pack", "pack size", "net weight", "net wt", "unit" }),
        ("desc", "Description", "जानकारी", new[] { "about", "details", "short description", "विवरण" }),
        ("name_hi", "Name Hindi", "हिंदी नाम", new[] { "hindi name", "name (hindi)", "नाम हिंदी" }),
        ("hsn", "HSN", "HSN", new[] { "hsn code", "hsn/sac" }),
        ("gst", "GST %", "GST %", new[] { "gst", "gst rate", "tax", "tax %", "gst%" }),
        ("show", "Show", "दिखाएँ", new[] { "published", "visible", "active", "status" }),
    };

    public static string HeaderText(string key)
    {
        var c = Columns.First(x => x.Key == key);
        return c.En == c.Hi ? c.En : $"{c.En} / {c.Hi}";
    }

    /// <summary>Maps header cells to column keys. Unknown headers are ignored (shown to the owner as "not used").</summary>
    public static Dictionary<int, string> MapHeaders(IList<string> header, out List<string> unknown)
    {
        unknown = new();
        var map = new Dictionary<int, string>();
        for (int i = 0; i < header.Count; i++)
        {
            var raw = (header[i] ?? "").Trim();
            if (raw.Length == 0) continue;
            string key = null;
            // "Name / नाम" -> try each part
            foreach (var part in raw.Split('/', '|', '(', ')').Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Prepend(raw.ToLowerInvariant()))
            {
                var p = part.TrimEnd('*', ':').Trim();
                foreach (var c in Columns)
                {
                    if (p == c.Key || p == c.En.ToLowerInvariant() || p == c.Hi.ToLowerInvariant() || c.Also.Contains(p))
                    {
                        key = c.Key;
                        break;
                    }
                }
                if (key != null) break;
            }
            if (key != null && !map.ContainsValue(key)) map[i] = key;
            else if (key == null) unknown.Add(raw);
        }
        return map;
    }

    /// <summary>RFC 4180-ish reader. Delimiter guessed from the first line (tab, comma or semicolon).</summary>
    public static List<List<string>> ParseDelimited(string text)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;
        text = text.TrimStart('﻿');
        var firstLine = text.Split('\n')[0];
        char d = firstLine.Count(c => c == '\t') > 0 ? '\t' : firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';

        var row = new List<string>();
        var cell = new StringBuilder();
        bool q = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (q)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else q = false;
                }
                else cell.Append(ch);
            }
            else if (ch == '"' && cell.Length == 0) q = true;
            else if (ch == d) { row.Add(cell.ToString().Trim()); cell.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString().Trim()); cell.Clear();
                if (row.Any(x => x.Length > 0)) rows.Add(row);
                row = new List<string>();
            }
            else cell.Append(ch);
        }
        row.Add(cell.ToString().Trim());
        if (row.Any(x => x.Length > 0)) rows.Add(row);
        return rows;
    }

    /// <summary>
    /// Free text from WhatsApp / notes, one product per line:
    ///   "Kaju Katli 500g 450 20pcs", "Rasgulla - ₹250 - 1kg", "Cotton Kurta M Red 799 stock 5".
    /// Name = words before the first price-like number. Weight/size/colour words become the variant.
    /// </summary>
    public static List<SheetRow> ParseTextList(string text)
    {
        var list = new List<SheetRow>();
        int line = 0;
        foreach (var rawLine in (text ?? "").Replace("\r", "").Split('\n'))
        {
            line++;
            var l = Regex.Replace(rawLine, @"^\s*(\d+[.)]|[-*•▪●])\s+", "").Trim();
            if (l.Length == 0) continue;
            var r = new SheetRow { Line = line, Raw = rawLine.Trim() };
            // "Kaju Katli,550,10" (a CSV line without a header): commas are separators, not "1,200" grouping.
            if (l.Count(ch => ch == ',') >= 2) l = l.Replace(",", " ; ");

            // weight like 250g / 1 kg / 500 gm
            var wm = Regex.Match(l, @"(?i)(?<![\w.])(\d+(?:\.\d+)?)\s*(kg|kgs|g|gm|gms|gram|grams|ml|ltr|l)(?![\w])");
            if (wm.Success) { r.Weight = NormWeight(wm.Value); l = l.Remove(wm.Index, wm.Length); }
            // stock like "20 pcs", "stock 5", "qty: 7"
            var sm = Regex.Match(l, @"(?i)(?:(?:stock|qty|quantity|स्टॉक)\s*[:=-]?\s*(\d+))|(?:(\d+)\s*(?:pcs|pc|pieces|piece|nos|पीस))");
            if (sm.Success) { r.Stock = sm.Groups[1].Success ? sm.Groups[1].Value : sm.Groups[2].Value; l = l.Remove(sm.Index, sm.Length); }
            // MRP
            var mm = Regex.Match(l, @"(?i)\bmrp\s*[:=-]?\s*(?:rs\.?|₹)?\s*(\d[\d,]*(?:\.\d+)?)");
            if (mm.Success) { r.Mrp = mm.Groups[1].Value; l = l.Remove(mm.Index, mm.Length); }
            // price: first remaining number, ₹/Rs optional
            var pm = Regex.Match(l, @"(?i)(?:rs\.?|₹|inr)?\s*(\d[\d,]*(?:\.\d+)?)\s*(?:/-|rs\.?|₹)?");
            if (pm.Success)
            {
                r.Price = pm.Groups[1].Value;
                var before = l[..pm.Index];
                var after = l[(pm.Index + pm.Length)..];
                l = before + " " + after;
                // a second bare number after the price = stock
                if (r.Stock == null)
                {
                    var s2 = Regex.Match(after, @"\b(\d{1,6})\b");
                    if (s2.Success) { r.Stock = s2.Groups[1].Value; l = before + " " + after.Remove(s2.Index, s2.Length); }
                }
            }
            // size / colour words
            var words = Regex.Split(l, @"[\s,;|\-–:]+").Where(w => w.Length > 0).ToList();
            var keep = new List<string>();
            foreach (var w in words)
            {
                var ws = w.Trim('(', ')', '.', '/');
                if (r.Size == null && Regex.IsMatch(ws, @"^(?i)(xs|s|m|l|xl|xxl|xxxl|[2-5]xl|free\s?size)$") && keep.Count > 0) { r.Size = CanonSize(ws); continue; }
                if (r.Colour == null && keep.Count > 0 && Colours.Any(c => string.Equals(c.Name, ws, StringComparison.OrdinalIgnoreCase) || c.Hi == ws)) { r.Colour = CanonColour(ws); continue; }
                if (ws.Length > 0) keep.Add(ws);
            }
            r.Name = string.Join(" ", keep).Trim(' ', '-', '–', ':', ',');
            list.Add(r);
        }
        return list;
    }

    /// <summary>Turns sheet rows (header + data) into <see cref="SheetRow"/>s.</summary>
    public static List<SheetRow> RowsFromTable(List<List<string>> table, out List<string> unknownHeaders, out bool headerFound)
    {
        unknownHeaders = new();
        headerFound = false;
        var result = new List<SheetRow>();
        if (table.Count == 0) return result;

        // The header may be below a title row or two ("Sharma Sweets price list").
        int hIdx = -1;
        Dictionary<int, string> map = null;
        for (int i = 0; i < Math.Min(5, table.Count); i++)
        {
            var m = MapHeaders(table[i], out var unk);
            if (m.Values.Contains("name") && (m.Values.Contains("price") || m.Count >= 3))
            {
                hIdx = i; map = m; unknownHeaders = unk; headerFound = true;
                break;
            }
        }
        if (map == null)
        {
            // No header: assume Name, Price, Stock.
            map = new() { [0] = "name", [1] = "price", [2] = "stock" };
            hIdx = -1;
        }

        for (int i = hIdx + 1; i < table.Count; i++)
        {
            var cells = table[i];
            string Get(string key) => map.Where(x => x.Value == key).Select(x => x.Key < cells.Count ? cells[x.Key]?.Trim() : null).FirstOrDefault().NullEmpty();
            var r = new SheetRow
            {
                Line = i + 1,
                Name = Get("name"), Price = Get("price"), Mrp = Get("mrp"), Stock = Get("stock"), Category = Get("category"),
                Sku = Get("sku"), Barcode = Get("barcode"), Group = Get("group"), Size = Get("size"), Colour = Get("colour"),
                Weight = Get("weight"), Desc = Get("desc"), NameHi = Get("name_hi"), Hsn = Get("hsn"), Gst = Get("gst"), Show = Get("show"),
            };
            if (r.Name == null && r.Price == null && r.Sku == null && r.Barcode == null) continue;
            // Example rows from our template are skipped on upload.
            if (r.Name != null && r.Name.StartsWith("EXAMPLE", StringComparison.OrdinalIgnoreCase)) continue;
            if (r.Size != null) r.Size = CanonSize(r.Size);
            if (r.Colour != null) r.Colour = CanonColour(r.Colour);
            if (r.Weight != null) r.Weight = NormWeight(r.Weight);
            result.Add(r);
        }
        return result;
    }

    /// <summary>
    /// Groups rows into products: same Group value, else same normalized name when the rows carry a size/colour/weight.
    /// </summary>
    public static List<SheetProduct> Group(List<SheetRow> rows)
    {
        var products = new List<SheetProduct>();
        var byKey = new Dictionary<string, SheetProduct>();
        foreach (var r in rows)
        {
            string key = r.Group.HasValue() ? "g:" + NormName(r.Group)
                : r.HasVariant ? "n:" + NormName(r.Name)
                : null;
            if (key != null && byKey.TryGetValue(key, out var p))
            {
                p.Rows.Add(r);
                continue;
            }
            p = new SheetProduct();
            p.Rows.Add(r);
            products.Add(p);
            if (key != null) byKey[key] = p;
        }
        return products;
    }

    /// <summary>Plain-words problems for one row (English key + args; the view translates). Empty = fine.</summary>
    public static List<string> RowProblems(SheetRow r, SheetProduct p, bool exists = false)
    {
        var e = new List<string>();
        var first = p.Rows[0];
        var name = r.Name ?? first.Name;
        if (name.IsEmpty()) e.Add("imp_err_name");
        // A product already in the shop may come with stock only (price stays as it is).
        if (r.Price.IsEmpty() && !exists && (r == first || first.Price.IsEmpty())) e.Add("imp_err_price_missing");
        else if (r.Price.HasValue() && (!TryMoney(r.Price, out var pr) || pr <= 0)) e.Add("imp_err_price_bad");
        if (r.Mrp.HasValue() && !TryMoney(r.Mrp, out _)) e.Add("imp_err_mrp_bad");
        if (r.Stock.HasValue() && !TryInt(r.Stock, out _)) e.Add("imp_err_stock_bad");
        if (r.Gst.HasValue() && !TryMoney(r.Gst.Replace("%", ""), out _)) e.Add("imp_err_gst_bad");
        if (p.Rows.Count > 1 && !r.HasVariant) e.Add("imp_err_variant_missing");
        return e;
    }

    public static bool ShowValue(string s)
        => s.IsEmpty() || !Regex.IsMatch(s.Trim(), @"^(?i)(no|n|0|false|hide|hidden|नहीं|ना)$");

    // ------------------------------------------------------------------------------------------ template --

    public static readonly string[] TemplateKeys = { "name", "price", "mrp", "stock", "category", "sku", "barcode", "group", "size", "colour", "weight", "desc", "name_hi", "hsn", "gst", "show" };

    public static List<string[]> TemplateRows() => new()
    {
        TemplateKeys.Select(HeaderText).ToArray(),
        new[] { "EXAMPLE Kaju Katli", "450", "500", "20", "Sweets", "", "", "kaju", "", "", "500g", "Pure ghee kaju katli", "काजू कतली", "2106", "5", "yes" },
        new[] { "EXAMPLE Kaju Katli", "880", "950", "10", "Sweets", "", "", "kaju", "", "", "1kg", "", "", "", "", "" },
        new[] { "EXAMPLE Cotton Kurta", "799", "999", "5", "Kurtas", "KURTA-RED-M", "", "kurta1", "M", "Red", "", "Soft cotton, daily wear", "सूती कुर्ता", "6204", "5", "yes" },
        new[] { "EXAMPLE Cotton Kurta", "799", "999", "3", "Kurtas", "KURTA-RED-L", "", "kurta1", "L", "Red", "", "", "", "", "", "" },
        new[] { "EXAMPLE Steel Bottle 1L", "349", "", "40", "Kitchen", "", "8901234567890", "", "", "", "", "", "", "", "18", "yes" },
    };

    public static string TemplateCsv()
    {
        var sb = new StringBuilder("﻿");
        foreach (var r in TemplateRows())
        {
            sb.Append(string.Join(",", r.Select(c => c.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + c.Replace("\"", "\"\"") + "\"" : c)));
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>A minimal valid .xlsx (one sheet, inline strings, bold header, wide columns). No library needed.</summary>
    public static byte[] TemplateXlsx(string sheetName = "Products")
    {
        var rows = TemplateRows();
        static string Esc(string s) => System.Security.SecurityElement.Escape(s ?? "");
        static string Col(int i) { var s = ""; i++; while (i > 0) { int m = (i - 1) % 26; s = (char)('A' + m) + s; i = (i - 1) / 26; } return s; }
        var sheet = new StringBuilder();
        sheet.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        sheet.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
        sheet.Append("<cols>");
        for (int c = 0; c < rows[0].Length; c++) sheet.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{(c == 0 || c == 11 ? 28 : 15)}\" customWidth=\"1\"/>");
        sheet.Append("</cols><sheetData>");
        for (int r = 0; r < rows.Count; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            for (int c = 0; c < rows[r].Length; c++)
            {
                var v = rows[r][c];
                if (v.Length == 0) continue;
                var style = r == 0 ? " s=\"1\"" : r > 0 ? " s=\"2\"" : "";
                bool num = r > 0 && Regex.IsMatch(v, @"^\d+(\.\d+)?$") && v.Length < 12;
                if (num) sheet.Append($"<c r=\"{Col(c)}{r + 1}\"{style}><v>{v}</v></c>");
                else sheet.Append($"<c r=\"{Col(c)}{r + 1}\" t=\"inlineStr\"{style}><is><t>{Esc(v)}</t></is></c>");
            }
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData></worksheet>");

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string path, string xml)
            {
                var e = zip.CreateEntry(path, CompressionLevel.Optimal);
                using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Add("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Add("xl/workbook.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"{Esc(sheetName)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Add("xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"3\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font><font><i/><sz val=\"11\"/><color rgb=\"FF6B645D\"/><name val=\"Calibri\"/></font></fonts><fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F6F5C\"/><bgColor indexed=\"64\"/></patternFill></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/><xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs></styleSheet>");
            Add("xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return ms.ToArray();
    }
}

/// <summary>One line of the owner's sheet or text list.</summary>
public class SheetRow
{
    public int Line { get; set; }
    public string Raw { get; set; }
    public string Name { get; set; }
    public string Price { get; set; }
    public string Mrp { get; set; }
    public string Stock { get; set; }
    public string Category { get; set; }
    public string Sku { get; set; }
    public string Barcode { get; set; }
    public string Group { get; set; }
    public string Size { get; set; }
    public string Colour { get; set; }
    public string Weight { get; set; }
    public string Desc { get; set; }
    public string NameHi { get; set; }
    public string Hsn { get; set; }
    public string Gst { get; set; }
    public string Show { get; set; }

    public bool HasVariant => Size.HasValue() || Colour.HasValue() || Weight.HasValue();

    /// <summary>(option, value) pairs of this row in a fixed order: Size, Colour, Weight.</summary>
    public IEnumerable<(string Option, string Value)> Options()
    {
        if (Size.HasValue()) yield return (CatalogCore.OptSize, Size);
        if (Colour.HasValue()) yield return (CatalogCore.OptColour, Colour);
        if (Weight.HasValue()) yield return (CatalogCore.OptWeight, Weight);
    }

    public string VariantLabel => string.Join(" / ", Options().Select(x => x.Value));
}

public class SheetProduct
{
    public List<SheetRow> Rows { get; } = new();
    public SheetRow First => Rows[0];
    public bool IsVariant => Rows.Any(r => r.HasVariant);
}
