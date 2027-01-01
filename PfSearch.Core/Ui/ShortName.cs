namespace PfSearch.Core.Ui;

/// <summary>A slot's member as a narrow panel shows them, without their world.</summary>
public static class ShortName
{
    /// <summary>"Kaito Rin (or VPR)" of "Kaito Rin@Odin (or VPR)".</summary>
    public static string Of(string member)
    {
        var at = member.IndexOf('@');
        if (at < 0)
        {
            return member.Trim();
        }

        var rest = member.IndexOf(' ', at);
        return (member[..at] + (rest < 0 ? "" : member[rest..])).Trim();
    }
}
