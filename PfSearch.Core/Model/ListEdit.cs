using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Model;

/// <summary>A change the player asked for to their notes or friend groups on pfsear.ch. Each click is one of its own, told apart by reference.</summary>
public abstract class ListEdit
{
    /// <summary>"Couldn't …", without why.</summary>
    public abstract string Failure { get; }

    /// <summary>Whether it was typed in a form, which shows itself why it failed and keeps what was typed.</summary>
    public virtual bool FromForm => false;

    /// <summary>Whether the friend is in the group once the pending edits, in order, went through.</summary>
    public static bool WillBeIn(ListedCharacter friend, FriendGroup group, IEnumerable<ListEdit> pending)
        => pending.OfType<SetMembership>().LastOrDefault(e => e.Friend.LodestoneId == friend.LodestoneId && e.Group.Id == group.Id)?.Member
           ?? friend.Groups.Contains(group.Id);
}

/// <summary>Replaces the note on someone on either list; an empty one removes it.</summary>
public sealed class WriteNote(ListedCharacter character, string note) : ListEdit
{
    public ListedCharacter Character => character;

    public string Note => note;

    public override string Failure => $"Couldn't save your note on {character.Name}";

    public override bool FromForm => true;
}

/// <summary>Makes a group, with a friend in it when one is given.</summary>
public sealed class MakeGroup(string name, string note, ListedCharacter? friend = null) : ListEdit
{
    public string Name => name;

    public string Note => note;

    public ListedCharacter? Friend => friend;

    public override string Failure => $"Couldn't make the group {name}";

    public override bool FromForm => friend == null;
}

/// <summary>Replaces a group's name and note.</summary>
public sealed class ChangeGroup(FriendGroup group, string name, string note) : ListEdit
{
    public FriendGroup Group => group;

    public string Name => name;

    public string Note => note;

    public override string Failure => $"Couldn't change {group.Name}";

    public override bool FromForm => true;
}

/// <summary>Deletes a group. Its members stay on the friend list.</summary>
public sealed class DeleteGroup(FriendGroup group) : ListEdit
{
    public FriendGroup Group => group;

    public override string Failure => $"Couldn't delete {group.Name}";
}

/// <summary>Puts a friend in a group, or takes them out.</summary>
public sealed class SetMembership(FriendGroup group, ListedCharacter friend, bool member) : ListEdit
{
    public FriendGroup Group => group;

    public ListedCharacter Friend => friend;

    public bool Member => member;

    public override string Failure => member ? $"Couldn't put {friend.Name} in {group.Name}" : $"Couldn't take {friend.Name} out of {group.Name}";
}

/// <summary>What an edit changed on pfsear.ch, to bring the known lists in line without loading them again.</summary>
public sealed record ListEditResult(FriendGroup? Group = null, ListedCharacter? Character = null, FriendGroup? Deleted = null)
{
    public CharacterLists ApplyTo(CharacterLists lists)
    {
        if (this.Deleted != null)
        {
            lists = lists.Without(this.Deleted);
        }

        if (this.Group != null)
        {
            lists = lists.With(this.Group);
        }

        return this.Character != null ? lists.With(this.Character) : lists;
    }
}
