using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Xml.Linq;

namespace KinBar.Core.Services;

public sealed record LocalExchange(string Code, decimal PerDollar, DateOnly Date)
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8) };
    public static string Currency => RegionInfo.CurrentRegion.ISOCurrencySymbol;

    public static LocalExchange? Parse(string xml, string code)
    {
        var day = XDocument.Parse(xml).Descendants().FirstOrDefault(x => x.Attribute("time") != null);
        if (!DateOnly.TryParseExact((string?)day?.Attribute("time"), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        decimal Rate(string currency) => currency == "EUR" ? 1 :
            (decimal?)day!.Elements().FirstOrDefault(x => (string?)x.Attribute("currency") == currency)?.Attribute("rate") ?? 0;
        var usd = Rate("USD");
        var local = Rate(code);
        return usd > 0 && local > 0 ? new(code, local / usd, date) : null;
    }

    public static async Task<LocalExchange?> LoadAsync(string code)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoreKin", "KinBar");
        var path = Path.Combine(folder, "ecb-rates.xml");
        LocalExchange? previous = null;
        try
        {
            if (File.Exists(path))
            {
                previous = Parse(await File.ReadAllTextAsync(path), code);
                if (previous != null && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddHours(-4)) return previous;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException or OverflowException) { }
        try
        {
            string xml = await Client.GetStringAsync("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml");
            var latest = Parse(xml, code);
            if (latest == null || latest.Date < previous?.Date) return previous;
            previous = latest;
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(path, xml);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or
            TaskCanceledException or System.Xml.XmlException or FormatException or OverflowException) { }
        return previous;
    }
}
