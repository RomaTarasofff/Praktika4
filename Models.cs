namespace Praktika4;

public sealed record Store(int Id, string Name, string Host, string PathPrefix)
{
    public bool Accepts(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.IdnHost.Equals(Host, StringComparison.OrdinalIgnoreCase) ||
         uri.IdnHost.Equals("www." + Host, StringComparison.OrdinalIgnoreCase)) &&
        uri.AbsolutePath.StartsWith(PathPrefix, StringComparison.Ordinal) &&
        uri.AbsolutePath.Length > PathPrefix.Length;
}

public sealed record Source(int Id, int ProductId, Store Store, string Url);
public sealed record PriceRow(string Product, string Store, long? Kopecks, DateTimeOffset At, string Trigger, string? Error);
public sealed record Offer(string Store, string Url, long? Latest, DateTimeOffset? Measured);
public sealed record Product(int Id, string Name, string Sku, IReadOnlyList<Offer> Offers, PriceRow? Minimum);
public sealed record Schedule(bool Enabled, int Minutes, DateTimeOffset Next);

public static class DashboardFormat
{
    public static string Price(long? kopecks) => kopecks.HasValue
        ? (kopecks.Value / 100m).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + " ₽"
        : "—";

    public static string Time(DateTimeOffset? date) => date?.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") ?? "—";
}
