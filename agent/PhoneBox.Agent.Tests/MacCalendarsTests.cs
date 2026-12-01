using PhoneBox.Agent;
using Xunit;

public class MacCalendarsTests
{
    // what PhoneBoxCalendar.app writes (ios/mac-calendar/main.swift)
    private const string Answer = """
        {"status":"authorized",
         "calendars":[
           {"id":"A","title":"Calendar","account":"iCloud","color":"#ff0000"},
           {"id":"B","title":"Calendar","account":"Exchange","color":"#00ff00"},
           {"id":"C","title":"Team","account":"Exchange","color":"#0000ff"}],
         "events":[
           {"title":"Dentist","start":1000,"end":2000,"allDay":false,"location":"Main St","calendar":"A"},
           {"title":"Stand-up","start":1500,"end":1800,"allDay":false,"calendar":"B"},
           {"title":"Offsite","start":0,"end":86400000,"allDay":true,"calendar":"C"},
           {"title":"Orphan","start":0,"end":1,"allDay":false,"calendar":"gone"}]}
        """;

    [Fact]
    public void ReadsTheHelpersAnswer()
    {
        var r = MacCalendars.Parse(Answer, 42);
        Assert.Equal("authorized", r.Status);
        Assert.Equal(3, r.Calendars.Count);
        Assert.Equal(4, r.Events.Count);
        Assert.Equal(42, r.Updated);
        Assert.Equal("Main St", r.Events[0].Location);
        Assert.Null(r.Events[1].Location);
    }

    [Fact]
    public void CalendarsThatAreOffAreLeftOutAndSharedTitlesGetTheirAccount()
    {
        var r = MacCalendars.Parse(Answer, 0);

        var all = MacCalendars.Events(r, new HashSet<string>());
        Assert.Equal(["Dentist", "Stand-up", "Offsite"], all.Select(e => e.Title));
        Assert.Equal("Calendar (iCloud)", all[0].Calendar);
        Assert.Equal("#ff0000", all[0].Color);
        Assert.Equal("Calendar (Exchange)", all[1].Calendar);
        Assert.Equal("Team", all[2].Calendar);
        Assert.True(all[2].AllDay);

        // with the iCloud one off, the Exchange "Calendar" is the only one left and keeps its plain name
        var some = MacCalendars.Events(r, new HashSet<string> { "A", "C" });
        Assert.Equal("Stand-up", some.Single().Title);
        Assert.Equal("Calendar", some.Single().Calendar);
    }

    [Fact]
    public void AnswerWithoutAccessHasNoEvents()
    {
        var r = MacCalendars.Parse("""{"status":"notDetermined","calendars":[],"events":[]}""", 0);
        Assert.Equal("notDetermined", r.Status);
        Assert.Empty(MacCalendars.Events(r, new HashSet<string>()));
    }
}
