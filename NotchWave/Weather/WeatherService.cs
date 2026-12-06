using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace NotchWave.Weather;

public sealed record Place(string Name, string Detail, double Latitude, double Longitude);

public sealed record WeatherNow(double Temperature, bool Fahrenheit, string Emoji, string Condition, string Place)
{
    public string Short => $"{Math.Round(Temperature)}°";
}

/// <summary>
/// Weather from Open-Meteo (free, no key), with MET Norway as a backup.
/// </summary>
public static class WeatherService
{
    private static readonly HttpClient http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        // MET Norway refuses requests without a descriptive User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NotchWave/0.1 (personal desktop app)");
        return client;
    }

    /// <summary>
    /// Where this PC is. First Windows' own location (precise, when Location is on in
    /// Settings → Privacy & security → Location, with desktop apps allowed), named with a
    /// reverse lookup; otherwise the internet connection's approximate city.
    /// </summary>
    public static async Task<Place?> DetectPlaceAsync(CancellationToken cancel = default)
    {
        try
        {
            var access = await Windows.Devices.Geolocation.Geolocator.RequestAccessAsync();
            if (access == Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed)
            {
                var locator = new Windows.Devices.Geolocation.Geolocator { DesiredAccuracy = Windows.Devices.Geolocation.PositionAccuracy.Default };
                var fix = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(8)).AsTask(cancel);
                var pos = fix.Coordinate.Point.Position;
                var named = await NameOfAsync(pos.Latitude, pos.Longitude, cancel);
                return named ?? new Place("Your location", "", pos.Latitude, pos.Longitude);
            }
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            // Location off or not allowed: fall back to the connection.
        }

        try
        {
            // ipwho.is: free, no key; the city of the internet connection.
            using var doc = JsonDocument.Parse(await http.GetStringAsync("https://ipwho.is/?fields=success,city,region,country,latitude,longitude", cancel));
            var r = doc.RootElement;
            if (r.TryGetProperty("success", out var ok) && ok.GetBoolean())
            {
                string detail = string.Join(", ", new[] { Str(r, "region"), Str(r, "country") }.Where(s => !string.IsNullOrEmpty(s)));
                return new Place(Str(r, "city") ?? "Your location", detail, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
            }
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
        }
        return null;
    }

    /// <summary>The town at a point (BigDataCloud's free client lookup, no key).</summary>
    private static async Task<Place?> NameOfAsync(double lat, double lon, CancellationToken cancel)
    {
        try
        {
            string url = $"https://api.bigdatacloud.net/data/reverse-geocode-client?latitude={lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}&localityLanguage=en";
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancel));
            var r = doc.RootElement;
            string? name = Str(r, "city");
            if (string.IsNullOrEmpty(name)) name = Str(r, "locality");
            if (string.IsNullOrEmpty(name)) return null;
            string detail = string.Join(", ", new[] { Str(r, "principalSubdivision"), Str(r, "countryName") }.Where(s => !string.IsNullOrEmpty(s)));
            return new Place(name, detail, lat, lon);
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Turns a city name into coordinates.</summary>
    public static async Task<Place?> FindPlaceAsync(string name, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.EscapeDataString(name.Trim());
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancel));
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
        var r = results[0];
        string detail = string.Join(", ", new[] { Str(r, "admin1"), Str(r, "country") }.Where(s => !string.IsNullOrEmpty(s)));
        return new Place(Str(r, "name") ?? name, detail, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
    }

    public static async Task<WeatherNow?> CurrentAsync(Place place, bool fahrenheit, CancellationToken cancel = default)
    {
        try
        {
            return await FromOpenMeteo(place, fahrenheit, cancel);
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested)
        {
            Debug.WriteLine($"weather: Open-Meteo failed ({ex.Message}), trying MET Norway");
        }
        try
        {
            return await FromMetNo(place, fahrenheit, cancel);
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested)
        {
            Debug.WriteLine($"weather: MET Norway failed too ({ex.Message})");
            return null;
        }
    }

    private static async Task<WeatherNow> FromOpenMeteo(Place place, bool fahrenheit, CancellationToken cancel)
    {
        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={place.Latitude:0.####}&longitude={place.Longitude:0.####}&current=temperature_2m,weather_code,is_day&timezone=auto");
        if (fahrenheit) url += "&temperature_unit=fahrenheit";

        using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancel));
        if (doc.RootElement.TryGetProperty("error", out _)) throw new HttpRequestException("Open-Meteo returned an error");
        var current = doc.RootElement.GetProperty("current");
        double temp = current.GetProperty("temperature_2m").GetDouble();
        int code = current.GetProperty("weather_code").GetInt32();
        bool day = current.GetProperty("is_day").GetInt32() == 1;
        var (emoji, text) = Describe(code, day);
        return new WeatherNow(temp, fahrenheit, emoji, text, place.Name);
    }

    private static async Task<WeatherNow> FromMetNo(Place place, bool fahrenheit, CancellationToken cancel)
    {
        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={place.Latitude:0.####}&lon={place.Longitude:0.####}");
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancel));
        var now = doc.RootElement.GetProperty("properties").GetProperty("timeseries")[0].GetProperty("data");
        double temp = now.GetProperty("instant").GetProperty("details").GetProperty("air_temperature").GetDouble();
        if (fahrenheit) temp = temp * 9 / 5 + 32;
        string symbol = now.TryGetProperty("next_1_hours", out var next)
            ? next.GetProperty("summary").GetProperty("symbol_code").GetString() ?? ""
            : "";
        var (emoji, text) = DescribeMetNo(symbol);
        return new WeatherNow(temp, fahrenheit, emoji, text, place.Name);
    }

    // WMO weather codes, as Open-Meteo reports them.
    private static (string, string) Describe(int code, bool day) => code switch
    {
        0 => (day ? "☀️" : "🌙", "Clear"),
        1 => (day ? "🌤️" : "🌙", "Mostly clear"),
        2 => ("⛅", "Partly cloudy"),
        3 => ("☁️", "Cloudy"),
        45 or 48 => ("🌫️", "Fog"),
        51 or 53 or 55 or 56 or 57 => ("🌦️", "Drizzle"),
        61 or 63 or 66 => ("🌧️", "Rain"),
        65 or 67 => ("🌧️", "Heavy rain"),
        71 or 73 or 77 => ("🌨️", "Snow"),
        75 => ("❄️", "Heavy snow"),
        80 or 81 => ("🌦️", "Showers"),
        82 => ("🌧️", "Heavy showers"),
        85 or 86 => ("🌨️", "Snow showers"),
        95 or 96 or 99 => ("⛈️", "Thunderstorm"),
        _ => ("🌡️", ""),
    };

    // MET Norway symbol codes, e.g. "partlycloudy_day", "lightrain".
    private static (string, string) DescribeMetNo(string symbol)
    {
        bool night = symbol.EndsWith("_night", StringComparison.Ordinal);
        string s = symbol.Split('_')[0];
        if (s.Contains("thunder")) return ("⛈️", "Thunderstorm");
        if (s.Contains("snow")) return ("🌨️", "Snow");
        if (s.Contains("sleet")) return ("🌨️", "Sleet");
        if (s.Contains("showers")) return ("🌦️", "Showers");
        if (s.Contains("heavyrain")) return ("🌧️", "Heavy rain");
        if (s.Contains("rain")) return ("🌧️", "Rain");
        return s switch
        {
            "clearsky" => (night ? "🌙" : "☀️", "Clear"),
            "fair" => (night ? "🌙" : "🌤️", "Mostly clear"),
            "partlycloudy" => ("⛅", "Partly cloudy"),
            "cloudy" => ("☁️", "Cloudy"),
            "fog" => ("🌫️", "Fog"),
            _ => ("🌡️", ""),
        };
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
