using System.Globalization;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// The latest reading of one Ambient Weather station, in metric units (the panel converts, as it does for Open-Meteo).
/// Any value the station does not report is null.
/// </summary>
public sealed record StationReading(
    string Name, long Time, double? TempC, double? FeelsC, double? DewC, double? Humidity,
    double? WindKph, double? GustKph, double? WindDir, double? RainRateMm, double? RainDayMm,
    double? PressureHpa, double? Uv, double? Solar, double? IndoorC, double? IndoorHumidity);

/// <summary>
/// A personal weather station on the Ambient Weather Network (rt.ambientweather.net, REST API v1). The API key and the
/// application key stay on this computer: the panel asks the agent (/api/weather/station) and gets the reading only.
/// The agent asks Ambient at most once a minute (stations upload about every minute and the API allows one call a
/// second per key), and only while a panel asks for it.
/// </summary>
public sealed class AmbientWeather(ConfigStore config, ILogger<AmbientWeather> log)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private const string Endpoint = "https://rt.ambientweather.net/v1/devices";
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AfterError = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private StationReading? _reading;
    private string? _error;
    private DateTime _at = DateTime.MinValue;
    private string _cacheKey = "";

    /// <summary>For the panel: { enabled, reading, error }. The reading stays the last good one while Ambient is out.</summary>
    public async Task<object> SnapshotAsync(CancellationToken ct)
    {
        var c = config.Get().AmbientWeather;
        if (!c.Ready) return new { enabled = false };
        var key = $"{c.ApiKey}|{c.ApplicationKey}|{c.Mac}";
        await _lock.WaitAsync(ct);
        try
        {
            if (key != _cacheKey) { _reading = null; _error = null; _at = DateTime.MinValue; _cacheKey = key; }
            var wait = _error is null ? Fresh : AfterError;
            if (DateTime.UtcNow - _at >= wait)
            {
                _at = DateTime.UtcNow;
                try
                {
                    var (reading, _) = await FetchAsync(c.ApiKey!, c.ApplicationKey!, c.Mac, ct);
                    _reading = reading;
                    _error = reading is null ? "No station found for this key" : null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _error = Redact(UserError(ex), c.ApiKey, c.ApplicationKey);
                    log.LogInformation("ambient weather: {error}", _error);
                }
            }
            return new { enabled = true, reading = _reading, error = _error };
        }
        finally { _lock.Release(); }
    }

    /// <summary>Settings › Weather › Test: a one-line result for the keys in the form (the saved ones stand in for blanks).</summary>
    public async Task<string> TestAsync(AmbientWeatherConfig body, CancellationToken ct)
    {
        var saved = config.Get().AmbientWeather;
        var apiKey = string.IsNullOrWhiteSpace(body.ApiKey) ? saved.ApiKey : body.ApiKey.Trim();
        var appKey = string.IsNullOrWhiteSpace(body.ApplicationKey) ? saved.ApplicationKey : body.ApplicationKey.Trim();
        if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(appKey)) return "Enter both the API key and the application key";
        try
        {
            var (reading, count) = await FetchAsync(apiKey, appKey, body.Mac, ct);
            if (reading is null)
                return count == 0 ? "Connected, but this account has no stations" : "Connected, but no station has that MAC address";
            var temp = reading.TempC is { } t ? $" · {t:0.#} °C / {t * 9 / 5 + 32:0.#} °F" : "";
            var more = count > 1 ? $" ({count} stations on this account)" : "";
            return $"OK: {reading.Name}{temp}{more}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return Redact(UserError(ex), apiKey, appKey); }
    }

    private static async Task<(StationReading? Reading, int Count)> FetchAsync(string apiKey, string appKey, string? mac, CancellationToken ct)
    {
        var url = $"{Endpoint}?applicationKey={Uri.EscapeDataString(appKey)}&apiKey={Uri.EscapeDataString(apiKey)}";
        using var res = await Http.GetAsync(url, ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException(null, null, res.StatusCode);
        var json = await res.Content.ReadAsStringAsync(ct);
        return Parse(json, mac);
    }

    /// <summary>The station with the given MAC address (any separator, any case), or the first one when none is given.</summary>
    internal static (StationReading? Reading, int Count) Parse(string json, string? mac)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return (null, 0);
        var count = doc.RootElement.GetArrayLength();
        var want = NormalizeMac(mac);
        foreach (var dev in doc.RootElement.EnumerateArray())
        {
            if (dev.ValueKind != JsonValueKind.Object) continue;
            if (want.Length > 0 && NormalizeMac(Str(dev, "macAddress")) != want) continue;
            if (!dev.TryGetProperty("lastData", out var d) || d.ValueKind != JsonValueKind.Object) continue;
            var name = dev.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object ? Str(info, "name") : null;
            var time = Num(d, "dateutc") is { } ms ? (long)ms : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return (new StationReading(
                Name: string.IsNullOrWhiteSpace(name) ? "Weather station" : name.Trim(),
                Time: time,
                TempC: FtoC(Num(d, "tempf")),
                FeelsC: FtoC(Num(d, "feelsLike")),
                DewC: FtoC(Num(d, "dewPoint")),
                Humidity: Num(d, "humidity"),
                WindKph: Round(Num(d, "windspeedmph") * 1.609344),
                GustKph: Round(Num(d, "windgustmph") * 1.609344),
                WindDir: Num(d, "winddir"),
                RainRateMm: Round(Num(d, "hourlyrainin") * 25.4, 2),
                RainDayMm: Round(Num(d, "dailyrainin") * 25.4, 2),
                PressureHpa: Round(Num(d, "baromrelin") * 33.8639),
                Uv: Num(d, "uv"),
                Solar: Num(d, "solarradiation"),
                IndoorC: FtoC(Num(d, "tempinf")),
                IndoorHumidity: Num(d, "humidityin")), count);
        }
        return (null, count);
    }

    internal static string NormalizeMac(string? mac) =>
        new((mac ?? "").Where(char.IsAsciiHexDigit).Select(char.ToLowerInvariant).ToArray());

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n)) return n;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) && double.IsFinite(n)) return n;
        return null;
    }

    private static double? FtoC(double? f) => f is { } v ? Math.Round((v - 32) * 5 / 9, 2) : null;
    private static double? Round(double? v, int digits = 1) => v is { } x ? Math.Round(x, digits) : null;

    private static string UserError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "Ambient Weather refused the keys: check the API key and the application key",
        HttpRequestException { StatusCode: (System.Net.HttpStatusCode)429 } => "Ambient Weather is rate limiting: try again in a minute",
        HttpRequestException { StatusCode: { } code } => $"Ambient Weather answered HTTP {(int)code}",
        TaskCanceledException => "Ambient Weather did not answer in time",
        JsonException => "Ambient Weather sent an answer PhoneBox could not read",
        _ => "Could not reach Ambient Weather",
    };

    /// <summary>Never show a key in an error, a log line or the panel.</summary>
    internal static string Redact(string text, params string?[] secrets)
    {
        foreach (var s in secrets)
            if (!string.IsNullOrEmpty(s)) text = text.Replace(s, "•••", StringComparison.Ordinal);
        return text;
    }
}
