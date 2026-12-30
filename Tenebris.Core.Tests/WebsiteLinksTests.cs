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
        => Assert.Equal("https://tenebris.example/recruitments/9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", WebsiteLinks.Recruitment(websiteBase, TestData.RecruitmentId));

    [Fact]
    public void TheApiUrlIsTheFallbackForARecruitmentsPage()
        => Assert.Equal("https://api.example/recruitments/9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", WebsiteLinks.Recruitment(WebsiteLinks.Base("", "https://api.example/"), TestData.RecruitmentId));

    [Theory]
    [InlineData("https://tenebris.example")]
    [InlineData("https://tenebris.example/ ")]
    public void ThePluginTokensSection(string websiteBase)
        => Assert.Equal("https://tenebris.example/me/settings#plugin", WebsiteLinks.PluginTokens(websiteBase));

    [Fact]
    public void AGroupOnTheFriendList()
        => Assert.Equal("https://tenebris.example/friend-list?group=3", WebsiteLinks.FriendGroup("https://tenebris.example/", 3));

    [Fact]
    public void TheNewRecruitmentForm()
        => Assert.Equal("https://tenebris.example/recruitments/new", WebsiteLinks.NewRecruitment("https://tenebris.example/"));
}
