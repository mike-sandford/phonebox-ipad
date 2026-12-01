using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>Ambient Weather station: parsing the devices list, picking a station, and keeping the keys off the phone.</summary>
public class AmbientWeatherTests
{
    private const string Devices = """
    [
      { "macAddress": "AA:BB:CC:00:00:01", "info": { "name": "Garage" }, "lastData": { "dateutc": 1764597600000, "tempf": 50 } },
      { "macAddress": "AA:BB:CC:00:00:02", "info": { "name": "Backyard" },
        "lastData": { "dateutc": 1764597660000, "tempf": 32, "feelsLike": 23, "dewPoint": "14", "humidity": 61,
                      "windspeedmph": 10, "windgustmph": 15.2, "winddir": 270, "hourlyrainin": 0.1, "dailyrainin": 1,
                      "baromrelin": 29.92, "uv": 2, "solarradiation": 310.5, "tempinf": 68, "humidityin": 40 } }
    ]
    """;

    [Fact]
    public void ReadsTheFirstStationWithoutAMac()
    {
        var (r, count) = AmbientWeather.Parse(Devices, null);
        Assert.Equal(2, count);
        Assert.Equal("Garage", r!.Name);
        Assert.Equal(10, r.TempC);
        Assert.Null(r.Humidity);
    }

    [Fact]
    public void PicksTheStationByMacAndConvertsToMetric()
    {
        var (r, _) = AmbientWeather.Parse(Devices, "aa-bb-cc-00-00-02");
        Assert.Equal("Backyard", r!.Name);
        Assert.Equal(1764597660000, r.Time);
        Assert.Equal(0, r.TempC);
        Assert.Equal(-5, r.FeelsC);
        Assert.Equal(-10, r.DewC); // a number sent as text still counts
        Assert.Equal(61, r.Humidity);
        Assert.Equal(16.1, r.WindKph);
        Assert.Equal(24.5, r.GustKph);
        Assert.Equal(270, r.WindDir);
        Assert.Equal(2.54, r.RainRateMm);
        Assert.Equal(25.4, r.RainDayMm);
        Assert.Equal(1013.2, r.PressureHpa);
        Assert.Equal(20, r.IndoorC);
    }

    [Fact]
    public void AnUnknownMacOrAnEmptyAccountGivesNoReading()
    {
        Assert.Null(AmbientWeather.Parse(Devices, "11:22:33:44:55:66").Reading);
        var (empty, none) = AmbientWeather.Parse("[]", null);
        Assert.Null(empty);
        Assert.Equal(0, none);
        var (error, zero) = AmbientWeather.Parse("{\"error\":\"x\"}", null);
        Assert.Null(error);
        Assert.Equal(0, zero);
    }

    [Fact]
    public void TheKeysNeverReachThePhoneConfig()
    {
        var cfg = new AgentConfig { AmbientWeather = new() { Enabled = true, ApiKey = "api-secret", ApplicationKey = "app-secret" } };
        var json = JsonSerializer.Serialize(cfg.ToPublic(), ConfigStore.WriteOpts);
        Assert.DoesNotContain("api-secret", json);
        Assert.DoesNotContain("app-secret", json);
        Assert.Contains("\"station\": true", json);

        cfg.AmbientWeather.ApplicationKey = null;
        Assert.Contains("\"station\": false", JsonSerializer.Serialize(cfg.ToPublic(), ConfigStore.WriteOpts));
    }

    [Fact]
    public void NullKeysKeepTheStoredOnesButEmptyCanClearThem()
    {
        var stored = new AmbientWeatherConfig { ApiKey = "a", ApplicationKey = "b" };
        var proposed = JsonSerializer.Deserialize<AgentConfig>("{\"ambientWeather\":{\"enabled\":true}}", ConfigStore.ReadOpts)!;
        Assert.True(ConfigStore.PreserveAmbientWeatherKeys(proposed, stored));
        Assert.Equal("a", proposed.AmbientWeather.ApiKey);
        Assert.Equal("b", proposed.AmbientWeather.ApplicationKey);

        proposed.AmbientWeather.ApiKey = "";
        proposed.AmbientWeather.ApplicationKey = "";
        Assert.False(ConfigStore.PreserveAmbientWeatherKeys(proposed, stored));
    }

    [Fact]
    public void ErrorsNeverShowAKey() =>
        Assert.Equal("bad ••• and •••", AmbientWeather.Redact("bad api-secret and app-secret", "api-secret", "app-secret", null));
}
