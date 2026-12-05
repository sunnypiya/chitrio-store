using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Attributes;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Data;

namespace Chitrio.Easy.Services;

/// <summary>
/// Spreadsheet / pasted list import: preview (what will happen, row by row, in plain words) and apply.
/// Existing products are UPDATED (stock added or set, as the owner chooses), never duplicated:
/// match by SKU, then barcode, then normalized name (+ size/colour/weight for variants).
/// </summary>
public class CatalogImport
{
    private readonly SmartDbContext _db;
    private readonly CatalogService _catalog;

    public CatalogImport(SmartDbContext db, CatalogService catalog)
    {
        _db = db;
        _catalog = catalog;
    }

    public sealed class PreviewLine
    {
        public int Line { get; set; }
        public string Name { get; set; }
        public string Variant { get; set; }
        public string Action { get; set; } // new | update | same | error
        public string MatchBy { get; set; }
        public int? ExistingId { get; set; }
        public int? OldStock { get; set; }
        public int? AddStock { get; set; }
        public int? SetStock { get; set; }
        public decimal? OldPrice { get; set; }
        public decimal? NewPrice { get; set; }
        public List<string> Errors { get; set; } = new();
        public List<string> Notes { get; set; } = new();
    }

    public sealed class Preview
    {
        public List<PreviewLine> Lines { get; set; } = new();
        public int New => Lines.Where(l => l.Action == "new").Select(l => l.Name).Distinct().Count();
        public int Updates => Lines.Count(l => l.Action == "update");
        public int Errors => Lines.Count(l => l.Action == "error");
        public int Ok => Lines.Count(l => l.Action != "error");
    }

    // ------------------------------------------------------------------------------------------ stash --

    private static string Dir()
    {
        var d = Path.Combine(Path.GetTempPath(), "chitrio-easy-import");
        Directory.CreateDirectory(d);
        // Old previews are removed after a day.
        foreach (var f in Directory.GetFiles(d).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))) { try { File.Delete(f); } catch { } }
        return d;
    }

    public static string Stash(int customerId, List<SheetRow> rows, string source)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        File.WriteAllText(Path.Combine(Dir(), $"{customerId}_{token}.json"), JsonSerializer.Serialize(new Stashed { Rows = rows, Source = source }));
        return token;
    }

    public sealed class Stashed
    {
        public List<SheetRow> Rows { get; set; }
        public string Source { get; set; }
    }

    public static Stashed Load(int customerId, string token)
    {
        if (token.IsEmpty() || !System.Text.RegularExpressions.Regex.IsMatch(token, "^[0-9a-f]{24}$")) return null;
        var f = Path.Combine(Dir(), $"{customerId}_{token}.json");
        return File.Exists(f) ? JsonSerializer.Deserialize<Stashed>(File.ReadAllText(f)) : null;
    }

    public static void Drop(int customerId, string token)
    {
        try { File.Delete(Path.Combine(Dir(), $"{customerId}_{token}.json")); } catch { }
    }

    // ------------------------------------------------------------------------------------------ reading --

    /// <summary>Reads .csv/.tsv/.txt or .xlsx/.xls into rows. Errors come back as text keys.</summary>
    public static List<SheetRow> Read(Stream s, string fileName, out string error, out List<string> unknown)
    {
        error = null;
        unknown = new();
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        List<List<string>> table;
        try
        {
            if (ext is ".xlsx" or ".xls")
            {
                table = new();
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                using var reader = ExcelDataReader.ExcelReaderFactory.CreateReader(s);
                while (reader.Read())
                {
                    var row = new List<string>();
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        var v = reader.GetValue(i);
                        row.Add(v switch
                        {
                            null => "",
                            double d => d.ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture),
                            DateTime dt => dt.ToString("yyyy-MM-dd"),
                            _ => v.ToString()
                        });
                    }
                    if (row.Any(x => x.Trim().Length > 0)) table.Add(row);
                    if (table.Count > 3000) break;
                }
            }
            else if (ext is ".csv" or ".tsv" or ".txt" or "")
            {
                using var sr = new StreamReader(s, System.Text.Encoding.UTF8, true);
                table = CatalogCore.ParseDelimited(sr.ReadToEnd());
            }
            else
            {
                error = "imp_err_file";
                return new();
            }
        }
        catch
        {
            error = "imp_err_read";
            return new();
        }
        var rows = CatalogCore.RowsFromTable(table, out unknown, out _);
        if (rows.Count == 0) error = "imp_err_empty";
        if (rows.Count > 2000) { rows = rows.Take(2000).ToList(); }
        return rows;
    }

    /// <summary>Pasted text: a copied sheet (tabs) or a WhatsApp-style list.</summary>
    public static List<SheetRow> ReadText(string text, out List<string> unknown)
    {
        unknown = new();
        if (text.IsEmpty()) return new();
        if (text.Contains('\t'))
        {
            return CatalogCore.RowsFromTable(CatalogCore.ParseDelimited(text), out unknown, out _);
        }
        // Comma/semicolon text pasted from a CSV: read it as a table when a header row is recognised,
        // otherwise as a plain list ("Kaju Katli 550, 10 pcs").
        if (text.Contains(',') || text.Contains(';'))
        {
            var rows = CatalogCore.RowsFromTable(CatalogCore.ParseDelimited(text), out var unk, out var header);
            if (header) { unknown = unk; return rows; }
        }
        return CatalogCore.ParseTextList(text).Take(2000).ToList();
    }

    // ------------------------------------------------------------------------------------------ preview --

    private async Task<(Product P, ProductVariantAttributeCombination C, string By)> MatchRowAsync(SheetProduct sp, SheetRow r, Product groupProduct)
    {
        // Row codes first (they can point at one exact variant), then the group's product by name.
        var m = await _catalog.FindAsync(r.Sku, r.Barcode, null);
        if (m != null) return (m.Product, m.Combo, m.By);
        var p = groupProduct;
        if (p == null) return (null, null, null);
        if (r.HasVariant && p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes)
        {
            var c = await _catalog.FindVariantAsync(p, r.Options().Select(o => o.Value));
            return (p, c, "name");
        }
        return (p, null, "name");
    }

    private async Task<(Product P, string By)> MatchGroupAsync(SheetProduct sp)
    {
        foreach (var r in sp.Rows)
        {
            var m = await _catalog.FindAsync(r.Sku, r.Barcode, null);
            if (m != null) return (m.Product, m.By);
        }
        var name = sp.First.Group.HasValue() && sp.First.Name.IsEmpty() ? sp.First.Group : sp.First.Name;
        var byName = await _catalog.FindByNameAsync(CatalogCore.NormName(name));
        return (byName, byName != null ? "name" : null);
    }

    public async Task<Preview> PreviewAsync(List<SheetRow> rows)
    {
        var pv = new Preview();
        var groups = CatalogCore.Group(rows);
        var seenSku = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var sp in groups)
        {
            var (gp, gBy) = await MatchGroupAsync(sp);
            foreach (var r in sp.Rows)
            {
                var line = new PreviewLine { Line = r.Line, Name = r.Name ?? sp.First.Name, Variant = r.VariantLabel.NullEmpty() };
                line.Errors.AddRange(CatalogCore.RowProblems(r, sp, gp != null));
                if (r.Sku.HasValue())
                {
                    var k = CatalogCore.NormCode(r.Sku);
                    if (seenSku.TryGetValue(k, out var other)) line.Errors.Add("imp_err_dup_sku|" + other);
                    else seenSku[k] = r.Line;
                }
                CatalogCore.TryMoney(r.Price ?? sp.First.Price, out var price);
                bool hasStock = CatalogCore.TryInt(r.Stock, out var stock);

                var (p, c, by) = await MatchRowAsync(sp, r, gp);
                if (line.Errors.Count > 0)
                {
                    line.Action = "error";
                }
                else if (p == null)
                {
                    line.Action = "new";
                    line.AddStock = line.SetStock = hasStock ? stock : null;
                    line.NewPrice = price;
                    if (!hasStock) line.Notes.Add(r.HasVariant ? "imp_note_variant_always" : "imp_note_always");
                }
                else
                {
                    line.ExistingId = p.Id;
                    line.MatchBy = by;
                    line.Name = p.Name;
                    int old = c != null ? c.StockQuantity : p.ManageInventoryMethod == ManageInventoryMethod.ManageStock ? p.StockQuantity : 0;
                    line.OldStock = c != null || p.ManageInventoryMethod == ManageInventoryMethod.ManageStock ? old : null;
                    if (r.HasVariant && c == null) line.Notes.Add("imp_note_new_variant");
                    if (!r.HasVariant && p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes && c == null)
                    {
                        line.Errors.Add("imp_err_needs_variant");
                        line.Action = "error";
                        pv.Lines.Add(line);
                        continue;
                    }
                    line.AddStock = hasStock ? old + stock : null;
                    line.SetStock = hasStock ? stock : null;
                    line.OldPrice = c?.Price ?? p.Price;
                    line.NewPrice = r.Price.HasValue() ? price : null;
                    bool priceChange = line.NewPrice.HasValue && line.NewPrice != line.OldPrice;
                    line.Action = hasStock || priceChange || (r.HasVariant && c == null) ? "update" : "same";
                }
                pv.Lines.Add(line);
            }
        }
        return pv;
    }

    // ------------------------------------------------------------------------------------------ apply --

    public sealed class ApplyResult
    {
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public List<int> ProductIds { get; } = new();
    }

    public async Task<ApplyResult> ApplyAsync(List<SheetRow> rows, string stockMode, bool autoHide)
    {
        var res = new ApplyResult();
        stockMode = stockMode == "set" ? "set" : "add";
        foreach (var sp in CatalogCore.Group(rows))
        {
            // Skip rows with problems; the rest of the group still goes in.
            var (p, _) = await MatchGroupAsync(sp);
            var good = sp.Rows.Where(r => CatalogCore.RowProblems(r, sp, p != null).Count == 0).ToList();
            res.Skipped += sp.Rows.Count - good.Count;
            if (good.Count == 0) continue;
            var first = sp.First;
            bool created = false;

            if (p == null)
            {
                var name = (first.Name ?? first.Group).Trim();
                CatalogCore.TryMoney(good.Select(r => r.Price).FirstOrDefault(x => x.HasValue()), out var basePrice);
                if (sp.IsVariant)
                {
                    // Base price = the lowest variant price (what the shop list shows as "from").
                    var prices = good.Select(r => CatalogCore.TryMoney(r.Price, out var x) ? x : 0).Where(x => x > 0).ToList();
                    if (prices.Count > 0) basePrice = prices.Min();
                }
                p = await _catalog.NewProductAsync(name, basePrice, CatalogCore.ShowValue(first.Show));
                created = true;
                if (CatalogCore.TryMoney(first.Mrp, out var mrp) && mrp > basePrice) p.ComparePrice = mrp;
                if (first.Desc.HasValue())
                {
                    p.ShortDescription = first.Desc.Truncate(2000);
                    p.FullDescription = "<p>" + System.Net.WebUtility.HtmlEncode(first.Desc).Replace("\n", "<br />") + "</p>";
                }
                if (!sp.IsVariant)
                {
                    if (first.Sku.HasValue()) p.Sku = CatalogCore.NormCode(first.Sku);
                    if (first.Barcode.HasValue()) p.Gtin = CatalogCore.NormCode(first.Barcode);
                }
                await _db.SaveChangesAsync();
                await _catalog.SetMainCategoryAsync(p.Id, await _catalog.CategoryIdAsync(first.Category));
                if (first.NameHi.HasValue()) await _catalog.SetHindiAsync(p, first.NameHi, null);
                res.Created++;
            }
            else if (!sp.IsVariant)
            {
                // fill a missing code on the existing product, never overwrite one
                if (first.Sku.HasValue() && p.Sku.IsEmpty()) p.Sku = CatalogCore.NormCode(first.Sku);
                if (first.Barcode.HasValue() && p.Gtin.IsEmpty()) p.Gtin = CatalogCore.NormCode(first.Barcode);
            }

            if (first.Hsn.HasValue() && (created || p.CustomsTariffNumber.IsEmpty())) p.CustomsTariffNumber = first.Hsn.Trim().Truncate(30);
            if (first.Gst.HasValue() && CatalogCore.TryMoney(first.Gst.Replace("%", ""), out var gst))
            {
                var tc = await _catalog.TaxCategoryForRateAsync(gst);
                if (tc > 0) p.TaxCategoryId = tc;
            }

            if (sp.IsVariant)
            {
                // Options = what the product has + what the sheet brings.
                var current = await _catalog.OptionsAsync(p.Id);
                var defs = new List<CatalogService.OptionDef>();
                foreach (var opt in new[] { CatalogCore.OptSize, CatalogCore.OptColour, CatalogCore.OptWeight })
                {
                    var vals = good.SelectMany(r => r.Options()).Where(o => o.Option == opt).Select(o => o.Value).ToList();
                    var cur = current.FirstOrDefault(c => c.ProductAttribute.Name.Equals(opt, StringComparison.OrdinalIgnoreCase)
                        || opt == CatalogCore.OptColour && c.ProductAttribute.Name.Equals("Color", StringComparison.OrdinalIgnoreCase));
                    var all = (cur?.ProductVariantAttributeValues.OrderBy(v => v.DisplayOrder).Select(v => v.Name) ?? Enumerable.Empty<string>()).Concat(vals)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (all.Count > 0) defs.Add(new CatalogService.OptionDef { Name = cur?.ProductAttribute.Name ?? opt, Values = all.Select(v => (v, (string)null)).ToList() });
                }
                // Keep other options the product already has (set in the full admin).
                foreach (var c in current.Where(c => !defs.Any(d => d.Name.Equals(c.ProductAttribute.Name, StringComparison.OrdinalIgnoreCase))))
                    defs.Add(new CatalogService.OptionDef { Name = c.ProductAttribute.Name, Values = c.ProductVariantAttributeValues.OrderBy(v => v.DisplayOrder).Select(v => (v.Name, v.Color)).ToList() });
                if (p.ManageInventoryMethod != ManageInventoryMethod.ManageStockByAttributes && !created)
                {
                    // A plain product gets sizes now: its old stock is not lost, it stays visible in the note.
                    p.ManageInventoryMethod = ManageInventoryMethod.ManageStockByAttributes;
                }
                await _catalog.SetOptionsAsync(p, defs, null);

                foreach (var r in good)
                {
                    var combo = (r.Sku.HasValue() || r.Barcode.HasValue() ? (await _catalog.FindAsync(r.Sku, r.Barcode, null))?.Combo : null);
                    if (combo == null || combo.ProductId != p.Id) combo = await _catalog.FindVariantAsync(p, r.Options().Select(o => o.Value));
                    if (combo == null) continue;
                    // Fill the combo's own facts.
                    if (r.Sku.HasValue()) combo.Sku = CatalogCore.NormCode(r.Sku);
                    if (r.Barcode.HasValue()) combo.Gtin = CatalogCore.NormCode(r.Barcode);
                    if (CatalogCore.TryMoney(r.Price, out var vp) && vp > 0) combo.Price = vp == p.Price ? null : vp;
                    if (CatalogCore.TryMoney(r.Mrp, out var vm) && vm > (combo.Price ?? p.Price)) combo.ComparePrice = vm;
                    if (CatalogCore.TryInt(r.Stock, out var st))
                    {
                        combo.StockQuantity = stockMode == "set" || created ? st : combo.StockQuantity + st;
                        combo.AllowOutOfStockOrders = false;
                    }
                    else if (created)
                    {
                        combo.AllowOutOfStockOrders = true; // no count given: always available
                    }
                    await _db.SaveChangesAsync();
                }
                await _catalog.RefreshVariantProductAsync(p);
            }
            else
            {
                var r = good[0];
                if (!created && CatalogCore.TryMoney(r.Price, out var np) && np > 0) p.Price = np;
                if (!created && CatalogCore.TryMoney(r.Mrp, out var nm) && nm > p.Price) p.ComparePrice = nm;
                if (CatalogCore.TryInt(r.Stock, out var st))
                {
                    await _catalog.ChangeStockAsync(p, null, created ? "set" : stockMode, st, autoHide);
                }
                else if (created)
                {
                    p.ManageInventoryMethod = ManageInventoryMethod.DontManageStock;
                }
                p.UpdatedOnUtc = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }
            if (!created) res.Updated++;
            res.ProductIds.Add(p.Id);
        }
        return res;
    }
}
