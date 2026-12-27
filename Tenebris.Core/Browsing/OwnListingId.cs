namespace Tenebris.Core.Browsing;

/// <summary>
/// The game's id of the player's own Party Finder listing, as last seen in the list or in its details, while the
/// listing is up. Null until it's seen: the game doesn't say it on posting.
/// </summary>
public sealed class OwnListingId
{
    private ulong self;
    private bool recruiting;
    private ulong? seen;
    private ulong? ended;

    public ulong? Current => this.recruiting ? this.seen : null;

    /// <param name="character">Content id of the character logged in, 0 for none.</param>
    /// <param name="isRecruiting">Their listing is up.</param>
    public void Update(ulong character, bool isRecruiting)
    {
        if (character != this.self)
        {
            this.self = character;
            this.seen = null;
            this.ended = null;
        }
        else if (this.recruiting && !isRecruiting)
        {
            this.ended = this.seen ?? this.ended;
            this.seen = null;
        }

        this.recruiting = isRecruiting;
    }

    /// <summary>
    /// The player's own listing was seen with that id. It counts just before the game says they're recruiting too, as
    /// that can take a moment after posting.
    /// </summary>
    /// <param name="fromDetails">From the details the game holds, which outlive a listing that ended; the list only has those that are up.</param>
    public void Seen(ulong id, bool fromDetails)
    {
        if (id != 0 && (id != this.ended || (this.recruiting && !fromDetails)))
        {
            this.seen = id;
        }
    }
}
