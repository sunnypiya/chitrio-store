using Chitrio.Easy.Services;

namespace Chitrio.Easy.Models;

public class CatalogToolsModel : EasyPage
{
    public int LowStockThreshold { get; set; }
    public bool AutoHide { get; set; }
    public int Drafts { get; set; }
    public int Deleted { get; set; }
}

public class VariantsModel : EasyPage
{
    public class Opt
    {
        public string Name { get; set; }
        public List<(string Name, string Color)> Values { get; set; } = new();
    }

    public int ProductId { get; set; }
    public string ProductName { get; set; }
    public decimal BasePrice { get; set; }
    public string BaseSku { get; set; }
    public string Kind { get; set; } = "size";
    public List<Opt> Options { get; set; } = new();
    public List<CatalogService.VariantRow> Rows { get; set; } = new();
    public List<(int Id, string Url)> Photos { get; set; } = new();
}

public class TrashModel : EasyPage
{
    public List<ProductRow> Rows { get; set; } = new();
}

public class ImportModel : EasyPage
{
    public string Token { get; set; }
    public string Source { get; set; }
    public CatalogImport.Preview Preview { get; set; }
    public List<string> Unknown { get; set; } = new();
}

public class PhotosModel : EasyPage
{
    public class Draft
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public decimal? Price { get; set; }
        public int? Stock { get; set; }
        public int CategoryId { get; set; }
        public string Desc { get; set; }
        public List<string> Thumbs { get; set; } = new();
        public string BigPhoto { get; set; }
        public int? MatchId { get; set; }
        public string MatchName { get; set; }
        public int? MatchStock { get; set; }
    }

    public List<Draft> Drafts { get; set; } = new();
    public List<(int Id, string Name)> Categories { get; set; } = new();
    public bool AiReady { get; set; }
}

public class ScanModel : EasyPage
{
    public string Mode { get; set; } = "find";
}

public class BulkModel : EasyPage
{
    public int[] Ids { get; set; } = Array.Empty<int>();
    public List<string> Names { get; set; } = new();
    public List<(int Id, string Name)> Categories { get; set; } = new();
}
