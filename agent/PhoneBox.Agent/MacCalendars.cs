using System.Diagnostics;
using System.Text.Json;

namespace PhoneBox.Agent;

public sealed record MacCalendarInfo(string Id, string Title, string Account, string Color);

public sealed record MacCalendarEvent(string Title, long Start, long End, bool AllDay, string? Location, string Calendar);

/// <summary>What PhoneBoxCalendar.app read. Status: "authorized", "notDetermined", "denied", "restricted", "writeOnly",
/// or the agent's own "unsupported" (not a Mac), "missing" (the helper is not installed) and "error".</summary>
public sealed record MacCalendarRead(string Status, IReadOnlyList<MacCalendarInfo> Calendars, IReadOnlyList<MacCalendarEvent> Events, string? Error, long Updated);

/// <summary>
/// The calendars of this Mac (Calendar.app's accounts: iCloud, Exchange / Microsoft 365, Google, CalDAV), read through
/// EventKit by a small helper app, PhoneBoxCalendar.app, built by ios/install-agent.sh next to the agent. macOS only
/// lets an app with a calendar usage description ask for access, and the agent is a bare executable, so the helper is
/// started through LaunchServices (`open`): that way the permission belongs to the helper, not to whatever started
/// the agent.
/// </summary>
public static class MacCalendars
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    [System.Runtime.Versioning.SupportedOSPlatformGuard("macos")]
    public static bool Supported => OperatingSystem.IsMacOS();

    /// <summary>The helper next to the agent, or in the installed agent's folder when the agent runs from the repo.</summary>
    public static string? HelperPath()
    {
        if (!Supported) return null;
        string[] dirs = [AppContext.BaseDirectory, AppPaths.InstallDir];
        return dirs.Select(d => Path.Combine(d, "PhoneBoxCalendar.app"))
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "Contents", "MacOS", "PhoneBoxCalendar")));
    }

    /// <summary>Reads the calendars and the events of the next days. <paramref name="ask"/> lets the helper show
    /// macOS's permission prompt (only from the settings page's button: a prompt every ten minutes would pile up).</summary>
    public static async Task<MacCalendarRead> ReadAsync(int days, bool ask, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!Supported) return new("unsupported", [], [], null, now);
        if (HelperPath() is not { } helper) return new("missing", [], [], null, now);
        await Gate.WaitAsync(ct);
        var dir = Path.Combine(Path.GetTempPath(), "phonebox-calendar-" + Environment.ProcessId);
        var file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Directory.CreateDirectory(dir);
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var psi = new ProcessStartInfo("/usr/bin/open");
            // -W wait for it to quit, -n a fresh instance, -j hidden; in the background unless it is to ask
            foreach (var a in ask ? new[] { "-W", "-n", "-j" } : ["-W", "-n", "-g", "-j"]) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add(helper);
            psi.ArgumentList.Add("--args");
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(file);
            psi.ArgumentList.Add("--days");
            psi.ArgumentList.Add(days.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (ask) psi.ArgumentList.Add("--ask");
            var run = await ToolProcess.RunAsync(psi, TimeSpan.FromSeconds(ask ? 180 : 60), ct);
            if (!File.Exists(file))
            {
                var why = (run.Error + " " + run.Output).Trim();
                return new("error", [], [], run.ExitCode == 0 ? "the calendar reader gave no answer" : why.Length > 0 ? why : "exit code " + run.ExitCode, now);
            }
            return Parse(await File.ReadAllTextAsync(file, ct), now);
        }
        catch (TimeoutException)
        {
            return new("error", [], [], "the calendar reader took too long", now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new("error", [], [], ex.Message, now);
        }
        finally
        {
            try { File.Delete(file); } catch { }
            Gate.Release();
        }
    }

    private sealed record Wire(string? Status, List<MacCalendarInfo>? Calendars, List<MacCalendarEvent>? Events, string? Error);

    internal static MacCalendarRead Parse(string json, long now)
    {
        var w = JsonSerializer.Deserialize<Wire>(json, Json) ?? new Wire("error", null, null, "empty answer");
        var cals = (w.Calendars ?? []).Where(c => c is not null && !string.IsNullOrEmpty(c.Id))
            .Select(c => c with { Title = c.Title ?? "", Account = c.Account ?? "", Color = c.Color ?? "#60a5fa" }).ToList();
        var events = (w.Events ?? []).Where(e => e is not null && !string.IsNullOrEmpty(e.Calendar)).ToList();
        return new(w.Status ?? "error", cals, events, w.Error, now);
    }

    /// <summary>The Agenda's events from a read: only the calendars that are on, named by their title (with the
    /// account when two calendars that are on share a title, e.g. "Calendar").</summary>
    internal static List<CalendarEvent> Events(MacCalendarRead read, ICollection<string> off)
    {
        var on = read.Calendars.Where(c => !off.Contains(c.Id)).ToList();
        var dupes = on.GroupBy(c => c.Title, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byId = on.ToDictionary(c => c.Id, c => (Name: dupes.Contains(c.Title) && c.Account.Length > 0 ? $"{c.Title} ({c.Account})" : c.Title, c.Color));
        return read.Events.Where(e => byId.ContainsKey(e.Calendar))
            .Select(e => new CalendarEvent(e.Title, e.Start, e.End, e.AllDay, e.Location, byId[e.Calendar].Name, byId[e.Calendar].Color))
            .ToList();
    }
}
