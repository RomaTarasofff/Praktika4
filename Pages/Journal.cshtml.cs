using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Praktika4.Pages;

public sealed class JournalModel(PriceDatabase database) : PageModel
{
    public List<PriceRow> Rows { get; private set; } = [];
    public List<Product> Products { get; private set; } = [];
    public int? ProductId { get; private set; }

    public void OnGet(int? productId)
    {
        Products = database.GetProducts();
        ProductId = productId;
        Rows = database.GetJournal(productId);
    }
}
