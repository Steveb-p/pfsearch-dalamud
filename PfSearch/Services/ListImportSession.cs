using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Services;

/// <summary>The latest import into one list, and starting another.</summary>
internal sealed record ListImportProgress(ListImport? Import = null, bool Starting = false, string? StartError = null, string? ProgressError = null)
{
    public bool Running => this.Starting || this.Import is { Running: true };
}

/// <summary>What's known of the lists on pfsear.ch and the imports into them, captured at one moment.</summary>
/// <param name="Lists">Null until they've loaded once.</param>
/// <param name="Revision">Goes up with every change.</param>
/// <param name="Removing">Who's being taken off their list.</param>
/// <param name="Made">The last group made here, and the edit that made it.</param>
internal sealed record ListImportStatus(
    bool Loading,
    CharacterLists? Lists,
    string? LoadError,
    ListImportProgress Friends,
    ListImportProgress Blacklist,
    int Revision,
    ListedCharacter? Removing = null,
    string? RemoveError = null,
    (ListEdit Edit, FriendGroup Group)? Made = null)
{
    public static ListImportStatus Idle { get; } = new(false, null, null, new ListImportProgress(), new ListImportProgress(), 0);

    /// <summary>The player's changes to their notes and groups that pfsear.ch hasn't answered yet, in order.</summary>
    public IReadOnlyList<ListEdit> Pending { get; init; } = [];

    /// <summary>The changes that didn't go through, and why: those from a form until it takes them over, the others until the player makes another.</summary>
    public IReadOnlyList<(ListEdit Edit, string Error)> Failed { get; init; } = [];

    /// <summary>Not while the lists are being loaded, or are about to be after an import: that could bring them back.</summary>
    public bool CanRemove => this.Lists != null && !this.Loading && this.Removing == null && this.Pending.Count == 0 && !this.Friends.Running && !this.Blacklist.Running;

    public ListImportProgress Of(CharacterList list) => list == CharacterList.Blacklist ? this.Blacklist : this.Friends;

    public ListImportStatus With(CharacterList list, ListImportProgress progress)
        => list == CharacterList.Blacklist ? this with { Blacklist = progress } : this with { Friends = progress };
}

/// <summary>
/// The friend list and blacklist on pfsear.ch, with the player's notes and groups: loading them, changing them or starting an import on the player's
/// click, and how far it is, asked about only while something watches. HTTP only; nothing here touches the game.
/// </summary>
internal sealed class ListImportSession(Configuration config, IPluginLog log, PfSearchApiClient api) : IDisposable
{
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(3);
    private static readonly CharacterList[] All = [CharacterList.Friends, CharacterList.Blacklist];

    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();

    private ListImportStatus status = ListImportStatus.Idle;
    private PfSearchConnection? connection;
    private bool checking;
    private bool editing;
    private bool loadAfterEdits;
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
                if (All.Any(l => this.status.Of(l).Import is { Running: true }) && !this.status.Loading && !this.checking && !this.editing && DateTimeOffset.UtcNow >= this.checkAt)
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
                this.editing = false;
                this.loadAfterEdits = false;
                this.status = ListImportStatus.Idle with { Revision = this.status.Revision + 1 };
            }
            else if (this.status.Loading || this.status.Removing != null || DateTimeOffset.UtcNow - this.loadedAt < unlessWithin)
            {
                return;
            }
            else if (this.status.Pending.Count > 0)
            {
                this.loadAfterEdits = true;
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
            loaded =>
            {
                this.Change(s => s with
                {
                    Loading = false,
                    Lists = loaded.Lists,
                    Friends = Loaded(s.Friends, loaded.Friends),
                    Blacklist = Loaded(s.Blacklist, loaded.Blacklist),
                });
                this.SendNextEdit(current);
            },
            error =>
            {
                this.Change(s => s with { Loading = false, LoadError = error });
                this.SendNextEdit(current);
            });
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
            removed =>
            {
                this.Change(s => s with { Removing = null, Lists = s.Lists?.Without(removed) });
                this.SendNextEdit(current);
            },
            error =>
            {
                this.Change(s => s with { Removing = null, RemoveError = $"Couldn't take {character.Name} off your list: {error}" });
                this.SendNextEdit(current);
            });
    }

    /// <summary>Changes a note or a group, on the player's click. One at a time in the order asked, so that no answer is older than what's shown.</summary>
    /// <returns>False when the lists aren't there to change.</returns>
    public bool Edit(ListEdit edit)
    {
        var current = config.GetConnection();
        lock (this.gate)
        {
            if (this.connection != current || this.status.Lists == null)
            {
                return false;
            }

            this.Change(s => s with { Pending = [.. s.Pending, edit], Failed = s.Failed.Where(f => f.Edit.FromForm).ToList() });
            this.SendNextEdit(current);
            return true;
        }
    }

    /// <summary>Forgets why that change didn't go through, or without one, why the last changes that weren't from a form didn't.</summary>
    public void ForgetFailed(ListEdit? edit = null)
    {
        lock (this.gate)
        {
            this.Change(s => s with { Failed = s.Failed.Where(f => edit == null ? f.Edit.FromForm : f.Edit != edit).ToList() });
        }
    }

    /// <summary>Sends the first pending edit, unless something is on its way that may bring the lists from before it. Caller holds the lock.</summary>
    private void SendNextEdit(PfSearchConnection current)
    {
        if (this.editing || this.checking || this.status.Loading || this.status.Removing != null)
        {
            return;
        }

        if (this.status.Pending.Count == 0)
        {
            if (this.loadAfterEdits)
            {
                this.loadAfterEdits = false;
                this.Load();
            }

            return;
        }

        this.editing = true;
        var edit = this.status.Pending[0];
        this.Run(
            current,
            ct => api.ApplyAsync(current, edit, ct),
            result =>
            {
                this.editing = false;
                this.Change(s => s with
                {
                    Pending = s.Pending.Skip(1).ToList(),
                    Lists = s.Lists == null ? null : result.ApplyTo(s.Lists),
                    Made = edit is MakeGroup && result.Group is { } made ? (edit, made) : s.Made,
                });
                this.SendNextEdit(current);
            },
            error =>
            {
                this.editing = false;
                this.loadAfterEdits = true; // it may have gone through, or been changed on the website meanwhile
                this.Change(s => s with { Pending = s.Pending.Skip(1).ToList(), Failed = [.. s.Failed, (edit, error)] });
                this.SendNextEdit(current);
            });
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
    private void CheckProgress(PfSearchConnection current)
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
                this.SendNextEdit(current);
            },
            error =>
            {
                this.checking = false;
                this.checkAt = DateTimeOffset.UtcNow + (ProgressEvery * 5);
                this.Change(s => running.Keys.Aggregate(s, (all, list) => all.With(list, all.Of(list) with { ProgressError = error })));
                this.SendNextEdit(current);
            });
    }

    /// <summary>The loaded import, unless a newer one was started while it loaded.</summary>
    private static ListImportProgress Loaded(ListImportProgress known, ListImport? loaded)
        => known.Import is { Running: true } started && (loaded == null || loaded.StartedAt < started.StartedAt) ? known : known with { Import = loaded, ProgressError = null };

    /// <summary>Runs a call in the background, and its outcome under the lock unless the server or token changed meanwhile.</summary>
    private void Run<T>(PfSearchConnection current, Func<CancellationToken, Task<T>> call, Action<T> done, Action<string> failed)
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
            catch (PfSearchApiException e)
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
