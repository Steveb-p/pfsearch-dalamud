using System.Collections.Generic;
using System.Linq;

namespace Tenebris.Core.Drafting;

/// <summary>
/// Open seats a sync leaves out as the ones reserved members join through: in a private listing the leader opens
/// their seats for them, and tenebris keeps those slots reserved on its own, so they'd count twice.
/// </summary>
public static class ReservedSeats
{
    /// <summary>
    /// The open seats to leave out, only as many as the seats and the reserved slots together go over what a
    /// recruitment holds (every one there's a reserved member for, in a private listing): for each reserved member in
    /// turn, the first open seat that takes one of their jobs.
    /// </summary>
    /// <param name="openSeats">The listing's open seats, by seat index, with the jobs each takes.</param>
    /// <param name="takenSeats">Seats with someone in them.</param>
    /// <param name="reservedJobs">For each reserved slot, the jobs its member joins as.</param>
    /// <param name="privateListing">The listing is private: its open seats are for whoever has the password, the reserved members first.</param>
    public static IReadOnlySet<int> SetAside(IReadOnlyList<(int Index, ulong Mask)> openSeats, int takenSeats, IReadOnlyList<ulong> reservedJobs, bool privateListing = false)
    {
        var excess = privateListing ? reservedJobs.Count : takenSeats + openSeats.Count + reservedJobs.Count - RecruitmentDraftBuilder.MaxSlots;
        var aside = new HashSet<int>();
        foreach (var jobs in reservedJobs)
        {
            if (aside.Count >= excess)
            {
                break;
            }

            var seat = openSeats.Where(s => !aside.Contains(s.Index) && (s.Mask & jobs) != 0).Select(s => (int?)s.Index).FirstOrDefault();
            if (seat is { } index)
            {
                aside.Add(index);
            }
        }

        return aside;
    }
}
