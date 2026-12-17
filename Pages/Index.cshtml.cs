using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;

namespace Praktika4.Pages;

public sealed class IndexModel(PriceDatabase database, CollectionWorker worker) : PageModel
{
    public List<Product> Products { get; private set; } = [];
    public IReadOnlyList<Store> Stores => PriceDatabase.Stores;
    public Schedule Schedule { get; private set; } = null!;
    public bool IsBusy => worker.IsBusy;
    public string? Error { get; private set; }

    [TempData]
    public string? Notice { get; set; }

    [BindProperty]
    public string? ProductName { get; set; }
    [BindProperty]
    public string? Sku { get; set; }
    [BindProperty]
    public string? RockyUrl { get; set; }
    [BindProperty]
    public string? IdealUrl { get; set; }

    public void OnGet() => Load();

    public IActionResult OnPostCollect()
    {
        Notice = worker.RequestManual()
            ? "Сбор запущен. Обновите результаты через несколько секунд."
            : "Сбор уже выполняется.";
        return RedirectToPage();
    }

    public IActionResult OnPostSchedule(bool enabled, int minutes)
    {
        if (minutes is < 1 or > 10080)
            return Fail("Укажите интервал от 1 до 10 080 минут.");

        database.SetSchedule(enabled, minutes, DateTimeOffset.UtcNow);
        Notice = enabled ? "Расписание сохранено." : "Автоматический сбор отключён.";
        return RedirectToPage();
    }

    public IActionResult OnPostProduct()
    {
        var name = ProductName?.Trim();
        var sku = Sku?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || string.IsNullOrWhiteSpace(sku) || sku.Length > 60)
            return Fail("Укажите название до 120 символов и артикул до 60 символов.");

        var urls = new List<(int, string)>();
        foreach (var (store, input) in Stores.Zip(new[] { RockyUrl, IdealUrl }))
        {
            if (string.IsNullOrWhiteSpace(input))
                continue;
            if (Normalize(store, input) is not { } link)
                return Fail($"Проверьте ссылку на карточку магазина «{store.Name}».");
            urls.Add((store.Id, link));
        }
        if (urls.Count == 0)
            return Fail("Добавьте хотя бы одну ссылку на товар.");

        try
        {
            database.AddProduct(name, sku, urls);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Fail("Товар с таким артикулом или ссылка уже есть в каталоге.");
        }
        Notice = "Товар добавлен.";
        return RedirectToPage();
    }

    public IActionResult OnPostSource(int productId, int storeId, string? url)
    {
        var store = Stores.FirstOrDefault(item => item.Id == storeId);
        if (store is null || Normalize(store, url) is not { } link)
            return Fail("Выберите магазин и укажите ссылку на его карточку товара.");

        try
        {
            database.AddSource(productId, store.Id, link);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Fail("Товар не найден, ссылка уже используется или этот магазин уже добавлен.");
        }
        Notice = "Ссылка добавлена.";
        return RedirectToPage();
    }

    private static string? Normalize(Store store, string? input)
    {
        if (input is null || input.Length > 1000 || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) ||
            !store.Accepts(uri))
            return null;
        return new UriBuilder(uri) { Host = store.Host, Query = "", Fragment = "" }.Uri.AbsoluteUri;
    }

    private IActionResult Fail(string message)
    {
        Error = message;
        Load();
        return Page();
    }

    private void Load()
    {
        Products = database.GetProducts();
        Schedule = database.GetSchedule();
    }
}
