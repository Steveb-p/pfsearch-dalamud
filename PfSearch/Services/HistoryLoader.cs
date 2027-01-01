using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Services;

/// <summary>A recruitment's history as last loaded.</summary>
/// <param name="Entries">Null until they've loaded.</param>
internal sealed record HistoryStatus(bool Busy, IReadOnlyList<HistoryEntry>? Entries, string? Error);

/// <summary>Loads what was done in a recruitment while its window is open, again whenever the recruitment changes.</summary>
internal sealed class HistoryLoader(Configuration config, IPluginLog log, PfSearchApiClient api) : IDisposable
{
    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();
    private HistoryStatus status = new(false, null, null);
    private (PfSearchConnection Connection, Guid Id)? shown;

    // The revision asked for last, and which request that was: an earlier one's answer is dropped.
    private int? askedRevision;
    private int request;

    public void Dispose()
    {
        this.cts.Cancel();
        this.cts.Dispose();
    }

    /// <summary>Loads it again on the next <see cref="For"/>, keeping what's shown meanwhile.</summary>
    public void Reload()
    {
        lock (this.gate)
        {
            this.askedRevision = null;
        }
    }

    /// <summary>The recruitment's history, asking for it when the recruitment is another or changed. Call every frame it's shown.</summary>
    public HistoryStatus For(Recruitment recruitment)
    {
        var connection = config.GetConnection();
        lock (this.gate)
        {
            if (this.shown != (connection, recruitment.Id))
            {
                this.shown = (connection, recruitment.Id);
                this.askedRevision = null;
                this.status = new HistoryStatus(false, null, null);
            }

            if (this.askedRevision != recruitment.Revision)
            {
                this.askedRevision = recruitment.Revision;
                this.status = this.status with { Busy = true, Error = null };
                var number = ++this.request;
                _ = Task.Run(() => this.LoadAsync(connection, recruitment.Id, number));
            }

            return this.status;
        }
    }

    private async Task LoadAsync(PfSearchConnection connection, Guid id, int number)
    {
        IReadOnlyList<HistoryEntry>? entries = null;
        string? error = null;
        try
        {
            entries = (await api.GetHistoryAsync(connection, id, this.cts.Token).ConfigureAwait(false)).Entries;
        }
        catch (PfSearchApiException e)
        {
            error = e.Message;
        }
        catch (Exception) when (this.cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            log.Error(e, "Loading a recruitment's history failed unexpectedly");
            error = $"Unexpected error: {e.Message}";
        }

        lock (this.gate)
        {
            if (number == this.request)
            {
                this.status = new HistoryStatus(false, entries ?? this.status.Entries, error);
            }
        }
    }
}
