using System.Reflection;
using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

/// <summary>People are shown by character, never by their Discord name: nothing reads a user's display name.</summary>
public class NoDiscordNamesTests
{
    [Fact]
    public void NoApiShapeHasADisplayName()
    {
        var offenders = typeof(User).Assembly.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Where(p => p.Name.Contains("DisplayName", StringComparison.OrdinalIgnoreCase))
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}");

        Assert.Empty(offenders);
    }

    [Fact]
    public void NoPluginOrCoreSourceMentionsDisplayName()
    {
        var root = RepositoryRoot();
        var offenders = new[] { "Tenebris", "Tenebris.Core" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(file => File.ReadAllText(file).Contains("displayName", StringComparison.OrdinalIgnoreCase))
            .Select(file => Path.GetRelativePath(root, file));

        Assert.Empty(offenders);
    }

    [Fact]
    public void AUserIsShownByTheirCharacterOrAsAMember()
    {
        Assert.Equal("Some One@Omega", new User { Id = 7, Character = new Character { Name = "Some One", World = "Omega" } }.Describe());
        Assert.Equal("a member", new User { Id = 8 }.Describe());
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Tenebris.Core")) && Directory.Exists(Path.Combine(dir.FullName, "Tenebris")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (with Tenebris and Tenebris.Core) wasn't found above " + AppContext.BaseDirectory);
    }
}
