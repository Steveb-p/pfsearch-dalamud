using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Tenebris.Core.Api;
using Tenebris.Core.Model;

namespace Tenebris.Services;

/// <summary>The latest import into one list, and starting another.</summary>
internal sealed record ListImportProgress(ListImport? Import = null, bool Starting = false, string? StartError = null, string? ProgressError = null)
{
    public bool Running => this.Starting || this.Import is { Running: true };
}

/// <summary>What's known of the lists on pfsear.ch and the imports into them, captured at one moment.</summary>
/// <param name="Lists">Null until they've loaded once.</param>
/// <param name="Revision">Goes up with every change.</param>
/// <param name="Removing">Who's being taken off their list.</param>
internal sealed record ListImportStatus(
    bool Loading,
    CharacterLists? Lists,
    string? LoadError,
    ListImportProgress Friends,
    ListImportProgress Blacklist,
    int Revision,
    ListedCharacter? Removing = null,
    string? RemoveError = null)
{
    public static ListImportStatus Idle { get; } = new(false, null, null, new ListImportProgress(), new ListImportProgress(), 0);

    /// <summary>Not while the lists are being loaded, or are about to be after an import: that could bring them back.</summary>
    public bool CanRemove => this.Lists != null && !this.Loading && this.Removing == null && !this.Friends.Running && !this.Blacklist.Running;

    public ListImportProgress Of(CharacterList list) => list == CharacterList.Blacklist ? this.Blacklist : this.Friends;

    public ListImportStatus With(CharacterList list, ListImportProgress progress)
        => list == CharacterList.Blacklist ? this with { Blacklist = progress } : this with { Friends = progress };
}

/// <summary>
/// The friend list and blacklist on pfsear.ch: loading them, taking someone off or starting an import on the player's
/// click, and how far it is, asked about only while something watches. HTTP only; nothing here touches the game.
/// </summary>
internal sealed class ListImportSession(Configuration config, IPluginLog log, TenebrisApiClient api) : IDisposable
{
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(3);
    private static readonly CharacterList[] All = [CharacterList.Friends, CharacterList.Blacklist];

    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();

    private ListImportStatus status = ListImportStatus.Idle;
    private TenebrisConnection? connection;
    private bool checking;
    private DateTimeOffset checkAt;
    private DateTimeOffset loadedAt;

    public void Dispose()
    {
        this.cts.Cancel();
        this.cts.Dispose();
    }

    /// <summary>What's known now. Loads it first for another server or token, and asks how far a running import is.</summary>
    public ListImportStatus Watch()
    {
        var current = config.GetConnection();
        lock (this.gate)
        {
            if (this.connection == current)
            {
                if (All.Any(l => this.status.Of(l).Import is { Running: true }) && !this.status.Loading && !this.checking && DateTimeOffset.UtcNow >= this.checkAt)
                {
                    this.CheckProgress(current);
                }

                return this.status;
            }
        }

        this.Load();
        lock (this.gate)
        {
            return this.status;
        }
    }

    /// <summary>Loads the lists and the latest imports, unless that was tried within <paramref name="unlessWithin"/>.</summary>
    public void Load(TimeSpan unlessWithin = default)
    {
        var current = config.GetConnection();
        if (!current.IsComplete)
        {
            return;
        }

        lock (this.gate)
        {
            if (this.connection != current)
            {
                this.connection = current;
                this.checking = false;
                this.status = ListImportStatus.Idle with { Revision = this.status.Revision + 1 };
            }
            else if (this.status.Loading || this.status.Removing != null || DateTimeOffset.UtcNow - this.loadedAt < unlessWithin)
            {
                return;
            }

            this.loadedAt = DateTimeOffset.UtcNow;
            this.Change(s => s with { Loading = true, LoadError = null });
        }

        this.Run(
            current,
            async ct => (
                Lists: await api.GetCharacterListsAsync(current, ct).ConfigureAwait(false),
                Friends: await api.GetListImportAsync(current, CharacterList.Friends, ct).ConfigureAwait(false),
                Blacklist: await api.GetListImportAsync(current, CharacterList.Blacklist, ct).ConfigureAwait(false)),
            loaded => this.Change(s => s with
            {
                Loading = false,
                Lists = loaded.Lists,
                Friends = Loaded(s.Friends, loaded.Friends),
                Blacklist = Loaded(s.Blacklist, loaded.Blacklist),
            }),
            error => this.Change(s => s with { Loading = false, LoadError = error }));
    }

    /// <summary>Takes the character off the list they're on, on the player's click.</summary>
    public void Remove(ListedCharacter character)
    {
        var current = config.GetConnection();
        lock (this.gate)
        {
            if (this.connection != current || !this.status.CanRemove)
            {
                return;
            }

            this.Change(s => s with { Removing = character, RemoveError = null });
        }

        this.Run(
            current,
            async ct =>
            {
                await api.RemoveListedCharacterAsync(current, character, ct).ConfigureAwait(false);
                return character;
            },
            removed => this.Change(s => s with { Removing = null, Lists = s.Lists?.Without(removed) }),
            error => this.Change(s => s with { Removing = null, RemoveError = $"Couldn't take {character.Name} off your list: {error}" }));
    }

    /// <summary>Starts an import into that list, on the player's click.</summary>
    public void Start(CharacterList list, IReadOnlyList<GameCharacter> characters)
    {
        var current = config.GetConnection();
        lock (this.gate)
        {
            if (this.connection != current || this.status.Of(list).Starting || characters.Count == 0)
            {
                return;
            }

            this.Change(s => s.With(list, s.Of(list) with { Starting = true, StartError = null, ProgressError = null }));
        }

        this.Run(
            current,
            ct => api.ImportCharactersAsync(current, list, characters, ct),
            started =>
            {
                this.checkAt = DateTimeOffset.UtcNow + ProgressEvery;
                this.Change(s => s.With(list, new ListImportProgress(started)));
            },
            error =>
            {
                this.Change(s => s.With(list, s.Of(list) with { Starting = false, StartError = error }));
                this.Load(); // another import may be running, started from somewhere else
            });
    }

    /// <summary>Caller holds the lock.</summary>
    private void CheckProgress(TenebrisConnection current)
    {
        this.checking = true;
        var running = All.Where(l => this.status.Of(l).Import is { Running: true }).ToDictionary(l => l, l => this.status.Of(l).Import!.StartedAt);
        this.Run(
            current,
            async ct =>
            {
                var imports = new Dictionary<CharacterList, ListImport?>();
                foreach (var list in running.Keys)
                {
                    imports[list] = await api.GetListImportAsync(current, list, ct).ConfigureAwait(false);
                }

                var done = imports.Values.Any(i => i is not { Running: true });
                return (Imports: imports, Lists: done ? await api.GetCharacterListsAsync(current, ct).ConfigureAwait(false) : null);
            },
            now =>
            {
                this.checking = false;
                this.checkAt = DateTimeOffset.UtcNow + ProgressEvery;
                this.Change(s =>
                {
                    foreach (var (list, import) in now.Imports)
                    {
                        if (s.Of(list).Import?.StartedAt == running[list])
                        {
                            s = s.With(list, s.Of(list) with { Import = import, ProgressError = null });
                        }
                    }

                    return s with { Lists = now.Lists ?? s.Lists };
                });
            },
            error =>
            {
                this.checking = false;
                this.checkAt = DateTimeOffset.UtcNow + (ProgressEvery * 5);
                this.Change(s => running.Keys.Aggregate(s, (all, list) => all.With(list, all.Of(list) with { ProgressError = error })));
            });
    }

    /// <summary>The loaded import, unless a newer one was started while it loaded.</summary>
    private static ListImportProgress Loaded(ListImportProgress known, ListImport? loaded)
        => known.Import is { Running: true } started && (loaded == null || loaded.StartedAt < started.StartedAt) ? known : known with { Import = loaded, ProgressError = null };

    /// <summary>Runs a call in the background, and its outcome under the lock unless the server or token changed meanwhile.</summary>
    private void Run<T>(TenebrisConnection current, Func<CancellationToken, Task<T>> call, Action<T> done, Action<string> failed)
    {
        var token = this.cts.Token;
        _ = Task.Run(async () =>
        {
            Action outcome;
            try
            {
                var result = await call(token).ConfigureAwait(false);
                outcome = () => done(result);
            }
            catch (TenebrisApiException e)
            {
                outcome = () => failed(e.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                log.Error(e, "Importing from the game failed unexpectedly");
                outcome = () => failed($"Unexpected error: {e.Message}");
            }

            lock (this.gate)
            {
                if (this.connection == current)
                {
                    outcome();
                }
            }
        });
    }

    /// <summary>Caller holds the lock.</summary>
    private void Change(Func<ListImportStatus, ListImportStatus> change)
        => this.status = change(this.status) with { Revision = this.status.Revision + 1 };
}
