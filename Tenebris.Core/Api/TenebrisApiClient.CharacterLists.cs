using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tenebris.Core.Model;

namespace Tenebris.Core.Api;

/// <summary>The friend list and blacklist endpoints. A 404 is a pfsear.ch without them: <see cref="TenebrisErrorKind.Unsupported"/>.</summary>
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
            var path = $"{CharacterListsPath}/characters/{Uri.EscapeDataString(character.LodestoneId)}/remove";
            using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, null, cancellationToken).ConfigureAwait(false);
            return true;
        });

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
