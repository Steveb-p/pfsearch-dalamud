using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>Connecting to pfsear.ch through the browser, in every window that needs it. Draw thread.</summary>
internal sealed class ConnectPanel(Configuration config, AccountConnection account)
{
    public AccountConnectionStatus Status => account.Status;

    /// <summary>In place of a window's contents while the plugin isn't connected.</summary>
    public void DrawInstead(string what)
    {
        UiText.Wrapped(UiKit.Grey, $"Connect the plugin to pfsear.ch to {what}.");
        this.Draw();
    }

    /// <summary>The Connect button, or what it's waiting for, and why it failed.</summary>
    public void Draw()
    {
        var website = config.GetWebsiteUrl();
        if (!Uri.TryCreate(website, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            UiText.Error("The website URL override in the debug window isn't a valid http(s) URL.");
            return;
        }

        var status = account.Status;
        if (status.WaitingAt is { } url)
        {
            UiText.Wrapped(UiKit.Orange, "Waiting for you to press Allow in your browser…");
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, "Open the page again"))
            {
                Util.OpenLink(url);
            }

            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
            {
                account.Cancel();
            }

            return;
        }

        using (ImRaii.Disabled(status.Disconnecting))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, "Connect to pfsear.ch", UiKit.PrimaryButton))
            {
                account.Connect();
            }
        }

        UiKit.Tooltip("Opens pfsear.ch in your browser, to sign in and allow the plugin.");
        this.DrawError();
    }

    public void DrawDisconnect()
    {
        using (ImRaii.Disabled(account.Status.Disconnecting))
        {
            if (ImGui.Button(account.Status.Disconnecting ? "Disconnecting…###disconnect" : "Disconnect###disconnect"))
            {
                account.Disconnect();
            }
        }

        UiKit.Tooltip("Revokes the plugin's access on pfsear.ch. You can connect again any time.");
    }

    public void DrawError()
    {
        if (account.Status.Error is { } error)
        {
            UiText.Error(error);
        }
    }
}
