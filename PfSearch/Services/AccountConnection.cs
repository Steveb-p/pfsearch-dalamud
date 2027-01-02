using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using PfSearch.Core.Api;

namespace PfSearch.Services;

/// <summary>Where connecting to pfsear.ch through the browser, or disconnecting, stands.</summary>
/// <param name="WaitingAt">The page waiting for the player's answer in the browser.</param>
internal sealed record AccountConnectionStatus(string? WaitingAt, bool Disconnecting, string? Error)
{
    public static AccountConnectionStatus Idle { get; } = new(null, false, null);
}

/// <summary>Connects the plugin to the player's pfsear.ch account through their browser, and disconnects it.</summary>
internal sealed class AccountConnection(Configuration config, Action saveConfig, PfSearchSession session, IFramework framework, IPluginLog log) : IDisposable
{
    private readonly CancellationTokenSource disposing = new();
    private CancellationTokenSource? waiting;
    private AccountConnectionStatus status = AccountConnectionStatus.Idle;

    public AccountConnectionStatus Status => Volatile.Read(ref this.status);

    /// <summary>Opens pfsear.ch in the browser, and waits for the player to allow the plugin there.</summary>
    public void Connect()
    {
        if (this.Status is { WaitingAt: not null } or { Disconnecting: true })
        {
            return;
        }

        BrowserSignIn signIn;
        try
        {
            signIn = new BrowserSignIn(config.GetWebsiteUrl());
        }
        catch (SocketException e)
        {
            log.Error(e, "Couldn't listen for the browser's answer");
            this.Fail($"Couldn't wait for your browser's answer: {e.Message}");
            return;
        }

        var stop = this.waiting = CancellationTokenSource.CreateLinkedTokenSource(this.disposing.Token);
        stop.CancelAfter(BrowserSignIn.Patience);
        Volatile.Write(ref this.status, AccountConnectionStatus.Idle with { WaitingAt = signIn.Url });
        Util.OpenLink(signIn.Url);

        var connection = config.GetConnection();
        _ = Task.Run(async () =>
        {
            using (signIn)
            {
                try
                {
                    var token = await signIn.WaitAsync((code, verifier, cancellationToken) => session.Api.ExchangeCodeAsync(connection, code, verifier, cancellationToken), stop.Token).ConfigureAwait(false);
                    if (token == null)
                    {
                        this.Fail("You cancelled it in the browser.");
                        return;
                    }

                    log.Information("Connected to pfsear.ch through the browser");
                    await this.UseTokenAsync(token).ConfigureAwait(false);
                }
                catch (PfSearchApiException e)
                {
                    this.Fail(e.Message);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    // Cancelled here sets its own status.
                    if (!this.disposing.IsCancellationRequested && this.Status.WaitingAt == signIn.Url)
                    {
                        this.Fail($"Your browser didn't answer within {BrowserSignIn.Patience.TotalMinutes:0} minutes.");
                    }
                }
                catch (Exception e)
                {
                    log.Error(e, "Connecting through the browser failed unexpectedly");
                    this.Fail($"Couldn't connect: {e.Message}");
                }
            }
        });
    }

    /// <summary>Stops waiting for the browser.</summary>
    public void Cancel()
    {
        Volatile.Write(ref this.status, AccountConnectionStatus.Idle);
        this.waiting?.Cancel();
    }

    /// <summary>Revokes the token on pfsear.ch and forgets it. Keeps it when pfsear.ch can't be reached, so that it can be tried again.</summary>
    public void Disconnect()
    {
        if (this.Status is { WaitingAt: not null } or { Disconnecting: true })
        {
            return;
        }

        Volatile.Write(ref this.status, AccountConnectionStatus.Idle with { Disconnecting = true });
        var connection = config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                await session.Api.RevokeTokenAsync(connection, this.disposing.Token).ConfigureAwait(false);
                await this.UseTokenAsync("").ConfigureAwait(false);
            }
            catch (PfSearchApiException e)
            {
                this.Fail($"Still connected: {e.Message}");
            }
            catch (OperationCanceledException) when (this.disposing.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                log.Error(e, "Disconnecting failed unexpectedly");
                this.Fail($"Couldn't disconnect: {e.Message}");
            }
        });
    }

    public void Dispose()
    {
        this.disposing.Cancel();
        this.disposing.Dispose();
    }

    /// <summary>On the framework thread, where the windows change the settings too.</summary>
    private Task UseTokenAsync(string token)
        => framework.RunOnFrameworkThread(() =>
        {
            config.Token = token;
            saveConfig();
            session.OnAccountChanged();
            Volatile.Write(ref this.status, AccountConnectionStatus.Idle);
        });

    private void Fail(string error) => Volatile.Write(ref this.status, AccountConnectionStatus.Idle with { Error = error });
}
