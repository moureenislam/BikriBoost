using System.ComponentModel.DataAnnotations;
using BikriBoost.Web.Models.Entities;

namespace BikriBoost.Web.ViewModels;

public class ProductListViewModel
{
    public string? Search { get; set; }
    public string? Category { get; set; }
    public List<string> Categories { get; set; } = [];
    public List<Product> Products { get; set; } = [];
}

public class ProductDetailsViewModel
{
    public Product Product { get; set; } = null!;
    public NewVariantInput NewVariant { get; set; } = new();
}

public class NewProductInput
{
    [Required(ErrorMessage = "Enter a product name.")]
    [MaxLength(200)]
    public string Name { get; set; } = "";
    [MaxLength(2000)]
    public string? Description { get; set; }
    [MaxLength(100)]
    public string? Category { get; set; }
    [Range(0, double.MaxValue, ErrorMessage = "The base price cannot be negative.")]
    public decimal BasePrice { get; set; }
}

public class NewVariantInput
{
    [Required(ErrorMessage = "Enter a SKU.")]
    [MaxLength(64)]
    public string Sku { get; set; } = "";
    [MaxLength(32)] public string? Size { get; set; }
    [MaxLength(32)] public string? Color { get; set; }
    [MaxLength(64)] public string? Material { get; set; }
    [Range(0, double.MaxValue, ErrorMessage = "Price cannot be negative.")]
    public decimal Price { get; set; }
    [Range(0, double.MaxValue, ErrorMessage = "Cost price cannot be negative.")]
    public decimal CostPrice { get; set; }
    [Range(0, int.MaxValue, ErrorMessage = "Initial stock cannot be negative.")]
    public int InitialStock { get; set; }
    [Range(0, int.MaxValue, ErrorMessage = "The safety threshold cannot be negative.")]
    public int SafetyThreshold { get; set; }
}

public class EditVariantInput
{
    [Range(0, double.MaxValue, ErrorMessage = "Price cannot be negative.")]
    public decimal Price { get; set; }
    [Range(0, double.MaxValue, ErrorMessage = "Cost price cannot be negative.")]
    public decimal CostPrice { get; set; }
    [Range(0, int.MaxValue, ErrorMessage = "The safety threshold cannot be negative.")]
    public int SafetyThreshold { get; set; }
}

public class AdjustStockInput
{
    public int Delta { get; set; }
    [MaxLength(300)] public string Note { get; set; } = "";
}
