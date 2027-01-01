using PfSearch.Core.Ui;

namespace PfSearch.Core.Tests;

public class WebsiteLinksTests
{
    [Theory]
    [InlineData("https://pfsearch.example", "https://api.example", "https://pfsearch.example")]
    [InlineData("https://pfsearch.example/", "https://api.example", "https://pfsearch.example")]
    [InlineData("  https://pfsearch.example//  ", null, "https://pfsearch.example")]
    [InlineData("", "https://api.example/", "https://api.example")]
    [InlineData("   ", "https://api.example", "https://api.example")]
    [InlineData(null, "https://api.example", "https://api.example")]
    public void TheWebsiteUrlWinsOverTheApiUrlWithoutTrailingSlashes(string? website, string? api, string expected)
        => Assert.Equal(expected, WebsiteLinks.Base(website, api));

    [Theory]
    [InlineData("https://pfsearch.example")]
    [InlineData("https://pfsearch.example/")]
    public void ARecruitmentsPage(string websiteBase)
        => Assert.Equal("https://pfsearch.example/recruitments/9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", WebsiteLinks.Recruitment(websiteBase, TestData.RecruitmentId));

    [Fact]
    public void TheApiUrlIsTheFallbackForARecruitmentsPage()
        => Assert.Equal("https://api.example/recruitments/9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", WebsiteLinks.Recruitment(WebsiteLinks.Base("", "https://api.example/"), TestData.RecruitmentId));

    [Theory]
    [InlineData("https://pfsearch.example")]
    [InlineData("https://pfsearch.example/ ")]
    public void ThePageToAllowThePlugin(string websiteBase)
        => Assert.Equal("https://pfsearch.example/plugin/connect?port=50123&state=abc&challenge=xyz", WebsiteLinks.Connect(websiteBase, 50123, "abc", "xyz"));

    [Theory]
    [InlineData("https://pfsearch.example")]
    [InlineData("https://pfsearch.example/ ")]
    public void ThePluginTokensSection(string websiteBase)
        => Assert.Equal("https://pfsearch.example/me/settings#plugin", WebsiteLinks.PluginTokens(websiteBase));
}
