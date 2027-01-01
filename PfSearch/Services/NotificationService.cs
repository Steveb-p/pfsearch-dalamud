using System.Collections.Concurrent;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;

namespace PfSearch.Services;

/// <summary>
/// Local-only notifications: a Dalamud toast and/or a line in the leader's own chat log. Nothing is sent anywhere.
/// <see cref="Enqueue"/> is thread-safe (the poller calls it); <see cref="Drain"/> runs on the framework thread.
/// </summary>
internal sealed class NotificationService(INotificationManager notificationManager, IChatGui chatGui, Configuration config)
{
    private const string ChatTag = "pfsear.ch";

    private readonly ConcurrentQueue<(string Title, string Message, NotificationType Type)> queue = new();

    public void Enqueue(string title, string message, NotificationType type = NotificationType.Info)
        => this.queue.Enqueue((title, message, type));

    public void Drain()
    {
        while (this.queue.TryDequeue(out var item))
        {
            if (config.NotifyToast)
            {
                notificationManager.AddNotification(new Notification
                {
                    Title = item.Title,
                    Content = item.Message,

                    // Collapsed, a toast would show the message without its title, among those of other plugins.
                    MinimizedText = $"{item.Title}: {item.Message}",
                    Type = item.Type,
                });
            }

            if (config.NotifyChat)
            {
                if (item.Type == NotificationType.Error)
                {
                    chatGui.PrintError($"{item.Title}: {item.Message}", ChatTag);
                }
                else
                {
                    chatGui.Print($"{item.Title}: {item.Message}", ChatTag);
                }
            }
        }
    }
}
