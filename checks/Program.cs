using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Praktika4;

var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Database:Path"] = path
}).Build();
var database = new PriceDatabase(config, new EnvironmentStub());
using var http = new HttpClient(new StoreResponses());
var reader = new PriceReader(http, config);
using var worker = new CollectionWorker(database, reader, NullLogger<CollectionWorker>.Instance);

try
{
    database.Initialize();
    var catalog = database.GetProducts();
    Check(catalog.Count == 2 && catalog.All(product => product.Offers.Count == 2 && product.Minimum is null),
        "Initial catalogue");
    database.AddProduct("Test judo gi", "CHECK-1",
        [(1, "https://rocky-shop.ru/ekipirovka-dlya-edinoborstv/check-404.html")]);
    database.AddSource(database.GetProducts().Single(p => p.Sku == "CHECK-1").Id, 2,
        "https://idealturnik.ru/product/check-ambiguous/");

    await worker.StartAsync(CancellationToken.None);
    Check(worker.RequestManual(), "Accept manual request");
    await WaitForCountAsync(6);
    Check(database.GetJournal(null).Count(r => r.Kopecks is null && r.Error is not null) == 2,
        "Log HTTP and malformed-price errors");
    Check(database.GetProducts().Where(p => p.Sku != "CHECK-1")
        .All(p => p.Minimum is { Kopecks: 374950, Store: "Идеальный турник" }),
        "Exact minimum and shop");

    database.SetSchedule(true, 1, DateTimeOffset.UtcNow.AddMinutes(-2));
    await WaitForCountAsync(12);
    Check(database.GetJournal(null).Count(row => row.Trigger == "schedule") == 6, "Scheduled prices");
    Check(database.GetSchedule().Next > DateTimeOffset.UtcNow, "Persist next scheduled time");
    database.SetSchedule(false, 10, DateTimeOffset.UtcNow);
    database.Initialize();
    Check(database.GetProducts().Count == 3 && database.GetJournal(null).Count == 12 &&
          database.GetSchedule() is { Enabled: false, Minutes: 10 }, "Persistence on restart");
    Console.WriteLine("Passed: manual collection, shop price parsing, errors, minimum, scheduled collection, persistence.");
}
finally
{
    await worker.StopAsync(CancellationToken.None);
    SqliteConnection.ClearAllPools();
    File.Delete(path);
}

static void Check(bool state, string description)
{
    if (!state)
        throw new InvalidOperationException(description);
}

async Task WaitForCountAsync(int expected)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (database.GetJournal(null).Count < expected || worker.IsBusy)
        await Task.Delay(100, timeout.Token);
}

sealed class StoreResponses : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var address = request.RequestUri!;
        if (address.AbsolutePath.Contains("check-404"))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var fragment = address.Host == "rocky-shop.ru" ? Offer("5490") : Offer("3749.50");
        if (address.AbsolutePath.Contains("check-ambiguous"))
            fragment += Offer("5000");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(fragment, System.Text.Encoding.UTF8, "text/html")
        });
    }

    private static string Offer(string price) =>
        $"""<div itemprop="offers" itemscope><meta itemprop="price" content="{price}"><meta itemprop="priceCurrency" content="RUB"></div>""";
}

sealed class EnvironmentStub : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "Checks";
    public string EnvironmentName { get; set; } = "Testing";
    public string ContentRootPath { get; set; } = Path.GetTempPath();
    public string WebRootPath { get; set; } = Path.GetTempPath();
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}
