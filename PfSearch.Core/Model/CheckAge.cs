using System;

namespace PfSearch.Core.Model;

public enum CheckState
{
    Never,
    Fresh,

    /// <summary>Long enough ago that what it showed may have changed since.</summary>
    Old,

    /// <summary>The last check didn't get through.</summary>
    Failed,
}

/// <summary>Whether what pfsear.ch last said can still be taken as how things are.</summary>
public static class CheckAge
{
    public static readonly TimeSpan OldAfter = TimeSpan.FromMinutes(5);

    /// <param name="last">When the last check that worked was.</param>
    /// <param name="failed">Whether one failed since.</param>
    /// <param name="interval">How far apart background checks are: one that's due isn't old yet.</param>
    /// <param name="live">Changes are heard of as they happen, so a check doesn't get old.</param>
    public static CheckState Of(DateTimeOffset? last, bool failed, TimeSpan interval, bool live, DateTimeOffset now)
    {
        if (failed)
        {
            return CheckState.Failed;
        }

        if (last is not { } at)
        {
            return CheckState.Never;
        }

        var oldAfter = interval * 2 > OldAfter ? interval * 2 : OldAfter;
        return !live && now - at > oldAfter ? CheckState.Old : CheckState.Fresh;
    }
}
