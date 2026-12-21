using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.UnitTests;

public class IndianStatesTests
{
    [Theory]
    [InlineData("mh", null, "Maharashtra")]
    [InlineData(" tamil  nadu ", "India", "Tamil Nadu")]
    [InlineData("Jammu & Kashmir", "INDIA", "Jammu and Kashmir")]
    [InlineData("29", "", "Karnataka")]
    [InlineData("Orissa", null, "Odisha")]
    [InlineData("GA", "USA", "GA")]           // Georgia, not Goa
    [InlineData(" Bavaria ", "Germany", "Bavaria")]
    [InlineData("Somewhere", "India", "Somewhere")] // unknown text is kept, never refused
    [InlineData("  ", "India", null)]
    [InlineData(null, "USA", null)]
    public void Spellings_become_the_official_name(string? state, string? country, string? expected) =>
        IndianStates.Normalize(state, country).Should().Be(expected);

    [Fact]
    public void Codes_are_unique_and_every_state_maps_to_itself()
    {
        IndianStates.All.Select(s => s.GstCode).Should().OnlyHaveUniqueItems().And.HaveCount(36);
        IndianStates.All.Should().OnlyContain(s => IndianStates.Normalize(s.Name) == s.Name && IndianStates.Normalize(s.GstCode) == s.Name);
    }
}
