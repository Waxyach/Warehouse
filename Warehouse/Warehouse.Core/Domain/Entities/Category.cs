namespace Warehouse.Core.Domain.Entities;

public sealed class Category
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ColorHex { get; set; } = "#3B82F6";

    public int SortOrder { get; set; }

    public ICollection<Material> Materials { get; set; } = [];
}

