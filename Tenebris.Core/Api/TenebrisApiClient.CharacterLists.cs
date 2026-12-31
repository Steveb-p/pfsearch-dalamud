using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tenebris.Core.Model;

namespace Tenebris.Core.Api;

/// <summary>The friend list and blacklist endpoints, with the notes and groups. For loading, importing and removing, a 404 is a pfsear.ch without them: <see cref="TenebrisErrorKind.Unsupported"/>.</summary>
public sealed partial class TenebrisApiClient
{
    private const string CharacterListsPath = "/api/plugin/character-lists";

    /// <summary><c>GET /api/plugin/character-lists</c>: the token owner's friend list and blacklist.</summary>
    public Task<CharacterLists> GetCharacterListsAsync(TenebrisConnection connection, CancellationToken cancellationToken)
        => IfSupported(async () =>
        {
            using var response = await this.SendAsync(connection, HttpMethod.Get, CharacterListsPath, null, null, cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync<CharacterLists>(response, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>The token owner's latest import into that list, or null with none in the last week.</summary>
    public Task<ListImport?> GetListImportAsync(TenebrisConnection connection, CharacterList list, CancellationToken cancellationToken)
        => IfSupported(async () =>
        {
            using var response = await this.SendAsync(connection, HttpMethod.Get, ImportPath(list), null, null, cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.NoContent ? null : await ReadBodyAsync<ListImport>(response, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Starts adding them to that list on pfsear.ch. 409 while another import into it runs.</summary>
    public Task<ListImport> ImportCharactersAsync(TenebrisConnection connection, CharacterList list, IReadOnlyList<GameCharacter> characters, CancellationToken cancellationToken)
        => IfSupported(async () =>
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(new ListImportRequest(characters), TenebrisJson.Options);
            using var response = await this.SendAsync(connection, HttpMethod.Post, ImportPath(list), null, json, cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync<ListImport>(response, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Takes the character off the token owner's friend list or blacklist, whichever they're on.</summary>
    public Task RemoveListedCharacterAsync(TenebrisConnection connection, ListedCharacter character, CancellationToken cancellationToken)
        => IfSupported(async () =>
        {
            using var response = await this.SendAsync(connection, HttpMethod.Post, CharacterPath(character, "remove"), null, null, cancellationToken).ConfigureAwait(false);
            return true;
        });

    /// <summary>Makes the player's change to their notes or groups. A 404 or 409 says what's in the way: a group that's gone, or a name that's taken.</summary>
    public async Task<ListEditResult> ApplyAsync(TenebrisConnection connection, ListEdit edit, CancellationToken cancellationToken)
    {
        const string groups = $"{CharacterListsPath}/groups";
        switch (edit)
        {
            case WriteNote write:
                return new ListEditResult(Character: await PostAsync<ListedCharacter>(CharacterPath(write.Character, "note"), new NoteRequest(write.Note)).ConfigureAwait(false));
            case MakeGroup { Friend: var friend } make:
                var made = await PostAsync<FriendGroup>(groups, new FriendGroupRequest(make.Name, make.Note)).ConfigureAwait(false);
                return new ListEditResult(made, friend == null ? null : await PostAsync<ListedCharacter>(MemberPath(made, friend)).ConfigureAwait(false));
            case ChangeGroup change:
                return new ListEditResult(await PostAsync<FriendGroup>($"{groups}/{change.Group.Id}", new FriendGroupRequest(change.Name, change.Note)).ConfigureAwait(false));
            case DeleteGroup delete:
                using (await this.SendAsync(connection, HttpMethod.Post, $"{groups}/{delete.Group.Id}/delete", null, null, cancellationToken).ConfigureAwait(false))
                {
                    return new ListEditResult(Deleted: delete.Group);
                }

            case SetMembership set:
                return new ListEditResult(Character: await PostAsync<ListedCharacter>(MemberPath(set.Group, set.Friend) + (set.Member ? "" : "/remove")).ConfigureAwait(false));
            default:
                throw new ArgumentOutOfRangeException(nameof(edit), edit.GetType().Name);
        }

        static string MemberPath(FriendGroup group, ListedCharacter friend) => $"{groups}/{group.Id}/members/{Uri.EscapeDataString(friend.LodestoneId)}";

        async Task<T> PostAsync<T>(string path, object? body = null)
            where T : class
        {
            var json = body == null ? null : JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), TenebrisJson.Options);
            using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, json, cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync<T>(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string CharacterPath(ListedCharacter character, string call) => $"{CharacterListsPath}/characters/{Uri.EscapeDataString(character.LodestoneId)}/{call}";

    private static string ImportPath(CharacterList list) => $"{CharacterListsPath}/{(list == CharacterList.Blacklist ? "blacklist" : "friends")}/import";

    private static async Task<T> IfSupported<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (TenebrisApiException e) when (e.Kind == TenebrisErrorKind.NotFound)
        {
            throw new TenebrisApiException(TenebrisErrorKind.Unsupported,
                "This pfsear.ch server doesn't support importing from the game yet.", e.StatusCode, e.ServerError, inner: e);
        }
    }
}
