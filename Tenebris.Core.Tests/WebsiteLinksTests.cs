using Tenebris.Core.Ui;

namespace Tenebris.Core.Tests;

public class WebsiteLinksTests
{
    [Theory]
    [InlineData("https://tenebris.example", "https://api.example", "https://tenebris.example")]
    [InlineData("https://tenebris.example/", "https://api.example", "https://tenebris.example")]
    [InlineData("  https://tenebris.example//  ", null, "https://tenebris.example")]
    [InlineData("", "https://api.example/", "https://api.example")]
    [InlineData("   ", "https://api.example", "https://api.example")]
    [InlineData(null, "https://api.example", "https://api.example")]
    public void TheWebsiteUrlWinsOverTheApiUrlWithoutTrailingSlashes(string? website, string? api, string expected)
        => Assert.Equal(expected, WebsiteLinks.Base(website, api));

    [Theory]
    [InlineData("https://tenebris.example")]
    [InlineData("https://tenebris.example/")]
    public void ARecruitmentsPage(string websiteBase)
        => Assert.Equal("https://tenebris.example/recruitments/42", WebsiteLinks.Recruitment(websiteBase, 42));

    [Fact]
    public void TheApiUrlIsTheFallbackForARecruitmentsPage()
        => Assert.Equal("https://api.example/recruitments/7", WebsiteLinks.Recruitment(WebsiteLinks.Base("", "https://api.example/"), 7));

    [Fact]
    public void TheNewRecruitmentForm()
        => Assert.Equal("https://tenebris.example/recruitments/new", WebsiteLinks.NewRecruitment("https://tenebris.example/"));
}
