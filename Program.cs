using System.Net;
using Praktika4;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorPages();
builder.Services.AddSingleton<PriceDatabase>();
builder.Services.AddHttpClient<PriceReader>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Praktika4-JudoPriceMonitor/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    AutomaticDecompression = DecompressionMethods.All,
    UseCookies = false
});
builder.Services.AddSingleton<CollectionWorker>();
builder.Services.AddHostedService(app => app.GetRequiredService<CollectionWorker>());

var app = builder.Build();
app.Services.GetRequiredService<PriceDatabase>().Initialize();
app.UseStaticFiles();
app.MapRazorPages();
app.Run();
