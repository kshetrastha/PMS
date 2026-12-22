using Pms.Application.Features.Properties;
using Pms.Domain.Common;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>IANA time zones resolve through TimeZoneConverter, so they also work on Windows servers without ICU.</summary>
public sealed class TimeZonesTests
{
    [Theory]
    [InlineData("Asia/Kuala_Lumpur")]
    [InlineData("Europe/London")]
    [InlineData("America/New_York")]
    [InlineData("UTC")]
    public void Iana_ids_are_accepted_and_offered(string id)
    {
        TimeZones.IsIana(id).ShouldBeTrue();
        TimeZones.IanaIds.ShouldContain(id);
        LocalTime.Zone(id).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("Singapore Standard Time")] // a Windows id
    [InlineData("Mars/Olympus")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_ids_are_rejected(string? id) => TimeZones.IsIana(id).ShouldBeFalse();

    [Fact]
    public void Kuala_Lumpur_is_utc_plus_eight() =>
        LocalTime.Zone("Asia/Kuala_Lumpur").GetUtcOffset(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)).ShouldBe(TimeSpan.FromHours(8));

    [Fact]
    public async Task Options_are_labelled_with_their_offset()
    {
        var options = await new GetTimeZonesQueryHandler().Handle(new GetTimeZonesQuery(), CancellationToken.None);
        options.ShouldContain(o => o.Id == "Asia/Kuala_Lumpur" && o.Label == "(UTC+08:00) Asia/Kuala_Lumpur");
        options.ShouldContain(o => o.Id == "America/New_York" && o.Label == "(UTC-05:00) America/New_York");
    }

    [Fact]
    public async Task Countries_are_two_letter_iso_codes_with_names()
    {
        var countries = await new GetCountriesQueryHandler().Handle(new GetCountriesQuery(), CancellationToken.None);
        countries.ShouldContain(c => c.Code == "MY" && c.Name == "Malaysia");
        countries.ShouldContain(c => c.Code == "SG");
        countries.ShouldAllBe(c => c.Code.Length == 2);
        countries.Select(c => c.Code).ShouldBeUnique();
    }
}
