using System.Globalization;
using System.Net;
using System.Text;
using AngleSharp.Html.Parser;

namespace Praktika4;

public sealed class PriceReader(HttpClient http, IConfiguration config)
{
    public async Task<long> ReadAsync(Source source, CancellationToken stoppingToken)
    {
        if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var address) || !source.Store.Accepts(address))
            throw new InvalidDataException("Ссылка не относится к карточкам выбранного магазина.");

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        requestTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Collection:RequestTimeoutSeconds", 15), 3, 60)));
        var token = requestTimeout.Token;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not Uri location ||
                    !Uri.TryCreate(address, location, out var next) || !source.Store.Accepts(next))
                    throw new InvalidDataException("Магазин перенаправил запрос за пределы карточек товара.");
                address = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType != "text/html")
                throw new InvalidDataException("Магазин вернул ответ другого формата.");

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, token)) != 0)
            {
                if (buffer.Length + read > 3_000_000)
                    throw new InvalidDataException("Размер страницы превысил 3 МБ.");
                buffer.Write(chunk, 0, read);
            }
            return await ParseAsync(Encoding.UTF8.GetString(buffer.ToArray()), source.Store.Id, token);
        }
        throw new InvalidDataException("Превышено число перенаправлений.");
    }

    public static async Task<long> ParseAsync(string html, int storeId, CancellationToken token)
    {
        var document = await new HtmlParser().ParseDocumentAsync(html, token);
        var prices = new HashSet<long>();
        foreach (var offer in document.QuerySelectorAll("[itemprop='offers'][itemscope]"))
        {
            var raw = offer.QuerySelector("[itemprop='price']")?.GetAttribute("content");
            var currency = offer.QuerySelector("[itemprop='priceCurrency']")?.GetAttribute("content");
            if (currency?.Equals("RUB", StringComparison.OrdinalIgnoreCase) == true && TryPrice(raw, out var value))
                prices.Add(value);
        }

        if (prices.Count == 1)
            return prices.Single();

        // This store explicitly marks the selected card's price in its Open Graph metadata.
        if (storeId == 2 && document.QuerySelector("meta[property='og:type']")?.GetAttribute("content") == "product" &&
            document.QuerySelector("meta[property='product:price:currency']")?.GetAttribute("content") == "RUB" &&
            TryPrice(document.QuerySelector("meta[property='product:price:amount']")?.GetAttribute("content"), out var metaPrice))
            return metaPrice;

        throw new InvalidDataException(prices.Count == 0
            ? "В карточке не найдена цена в рублях."
            : "В карточке указаны разные цены. Нужна ссылка на конкретный вариант.");
    }

    private static bool TryPrice(string? raw, out long kopecks)
    {
        kopecks = 0;
        if (!decimal.TryParse(raw?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var rubles) ||
            rubles <= 0 || rubles > 10_000_000 || rubles * 100 != decimal.Truncate(rubles * 100))
            return false;
        kopecks = (long)(rubles * 100);
        return true;
    }
}
