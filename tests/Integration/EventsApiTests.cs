using System.Net;
using System.Net.Http.Json;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>The sample feature: add, edit and list.</summary>
public class EventsApiTests(PostgresFixture pg) : ApiTests(pg)
{
    [Fact]
    public async Task An_event_is_added_listed_and_edited()
    {
        var added = await Client.PostAsJsonAsync("/api/v1/events",
            new { title = "  Committee meeting ", startsAt = "2027-03-01T18:30:00-05:00", location = "", description = "Bring the minutes." }, Ct);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var body = await JsonAsync(added);
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Committee meeting", body.GetProperty("title").GetString()); // trimmed
        Assert.Null(body.GetProperty("location").GetString());                     // blank is none
        Assert.Equal(DateTimeOffset.Parse("2027-03-01T23:30:00Z"), body.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(TimeSpan.Zero, body.GetProperty("startsAt").GetDateTimeOffset().Offset);

        var edited = await Client.PutAsJsonAsync($"/api/v1/events/{id}", new { title = "Annual meeting", startsAt = "2027-03-02T18:30:00Z", location = "The hall" }, Ct);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var listed = (await JsonAsync(await Client.GetAsync("/api/v1/events", Ct))).EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == id);
        Assert.Equal(("Annual meeting", "The hall"), (listed.GetProperty("title").GetString(), listed.GetProperty("location").GetString()));
        Assert.Null(listed.GetProperty("description").GetString()); // an edit replaces the whole event
    }

    [Fact]
    public async Task The_list_is_latest_first_and_the_limit_leaves_out_the_oldest()
    {
        foreach (var year in new[] { 2101, 2103, 2102 })
            (await Client.PostAsJsonAsync("/api/v1/events", new { title = $"In {year}", startsAt = $"{year}-01-01T00:00:00Z" }, Ct)).EnsureSuccessStatusCode();

        var titles = (await JsonAsync(await Client.GetAsync("/api/v1/events?limit=2", Ct))).EnumerateArray().Select(e => e.GetProperty("title").GetString());

        Assert.Equal(["In 2103", "In 2102"], titles);
    }

    public static TheoryData<string, string> Refused() => new()
    {
        { """{"title":"   ","startsAt":"2027-01-01T00:00:00Z"}""", "title" },
        { """{"startsAt":"2027-01-01T00:00:00Z"}""", "title" },
        { $$"""{"title":"{{new string('x', 201)}}","startsAt":"2027-01-01T00:00:00Z"}""", "title" },
        { """{"title":"No time"}""", "startsAt" },
        { $$"""{"title":"x","startsAt":"2027-01-01T00:00:00Z","location":"{{new string('x', 201)}}"}""", "location" },
        { $$"""{"title":"x","startsAt":"2027-01-01T00:00:00Z","description":"{{new string('x', 2001)}}"}""", "description" },
        // PostgreSQL text cannot hold a NUL, which JSON can carry.
        { """{"title":"a\u0000b","startsAt":"2027-01-01T00:00:00Z"}""", "title" },
        { """{"title":"x","startsAt":"2027-01-01T00:00:00Z","location":"a\u0000b"}""", "location" },
        { """{"title":"x","startsAt":"2027-01-01T00:00:00Z","description":"a\u0000b"}""", "description" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task What_cannot_be_an_event_is_422_naming_the_field_on_add_and_on_edit(string body, string field)
    {
        var id = await NewEventAsync(Pg, "Unchanged");
        foreach (var response in new[]
                 {
                     await Client.PostAsync("/api/v1/events", Ceremony.Json(body), Ct),
                     await Client.PutAsync($"/api/v1/events/{id}", Ceremony.Json(body), Ct),
                 })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal([field], (await JsonAsync(response)).GetProperty("errors").EnumerateObject().Select(p => p.Name));
        }
        Assert.Equal("Unchanged", await Pg.ScalarAsync<string>($"SELECT title FROM event WHERE id = '{id}'"));
    }

    [Fact]
    public async Task Editing_an_event_that_is_not_there_is_404() =>
        Assert.Equal(HttpStatusCode.NotFound, (await Client.PutAsync($"/api/v1/events/{Guid.NewGuid()}", Ceremony.Json(EventJson), Ct)).StatusCode);

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task A_limit_out_of_range_is_422(int limit) =>
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Client.GetAsync($"/api/v1/events?limit={limit}", Ct)).StatusCode);
}
