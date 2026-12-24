using Microsoft.AspNetCore.SignalR;

namespace Notification.Service.Hubs;

public class NotificationHub : Hub
{
    public async Task Subscribe(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return;

        var groupName = GetUserGroup(username);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
    }

    public static string GetUserGroup(string username) =>
        $"user:{username.Trim().ToLowerInvariant()}";
}
