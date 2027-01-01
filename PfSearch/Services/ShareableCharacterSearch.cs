using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Services;

/// <summary>Who a private recruitment can be shared with, for what's typed.</summary>
/// <param name="Characters">Null until they've loaded.</param>
internal sealed record ShareableSearchStatus(IReadOnlyList<ShareableCharacter>? Characters, string? Error);

/// <summary>
/// Finds the characters a private recruitment can be shared with: the player's friends on pfsear.ch, or others by name.
/// Asks only while a picker is open, once the typing pauses.
/// </summary>
internal sealed class ShareableCharacterSearch(Configuration config, IPluginLog log, PfSearchApiClient api) : IDisposable
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(300);

    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();
    private ShareableSearchStatus status = new(null, null);
    private string? wanted;
    private DateTimeOffset askAt;
    private bool asked;

    public void Dispose()
    {
        this.cts.Cancel();
        this.cts.Dispose();
    }

    /// <summary>Forgets what was found, as a picker opens.</summary>
    public void Reset()
    {
        lock (this.gate)
        {
            this.wanted = null;
        }
    }

    /// <summary>What's found for the text, asking for it when it's new. Call every frame a picker is open.</summary>
    public ShareableSearchStatus For(string text)
    {
        var query = text.Trim();
        lock (this.gate)
        {
            if (query != this.wanted)
            {
                this.askAt = DateTimeOffset.UtcNow + (query.Length == 0 ? TimeSpan.Zero : TypingPause);
                this.wanted = query;
                this.asked = false;
                this.status = new ShareableSearchStatus(null, null);
            }

            if (!this.asked && DateTimeOffset.UtcNow >= this.askAt)
            {
                this.asked = true;
                _ = Task.Run(() => this.AskAsync(query));
            }

            return this.status;
        }
    }

    private async Task AskAsync(string query)
    {
        ShareableSearchStatus answer;
        try
        {
            var found = await api.GetShareableCharactersAsync(config.GetConnection(), query, this.cts.Token).ConfigureAwait(false);
            answer = new ShareableSearchStatus(found.Characters, null);
        }
        catch (PfSearchApiException e)
        {
            answer = new ShareableSearchStatus(null, e.Message);
        }
        catch (Exception) when (this.cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            log.Error(e, "Looking up characters to share a recruitment with failed unexpectedly");
            answer = new ShareableSearchStatus(null, $"Unexpected error: {e.Message}");
        }

        lock (this.gate)
        {
            if (query == this.wanted)
            {
                this.status = answer;
            }
        }
    }
}
