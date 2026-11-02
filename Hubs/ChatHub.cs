using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Security.Claims;

namespace Hubs;

/// <summary>
/// Canal de tiempo real del chat (RQF06). Solo empuja eventos al cliente: los mensajes
/// se envían por REST (ChatController) para validar permisos y guardarlos en un solo lugar.
/// Cada conexión se une al grupo de su usuario, así un mensaje llega a todas sus pestañas.
/// </summary>
[Authorize(Roles = "DOCENTE, ESPECIALISTA, TUTOR")]
public class ChatHub : Hub
{
    public const string Path = "/api/chat/hub";
    public const string MessageEvent = "mensaje";

    public static string UserGroup(Guid userId) => $"user:{userId}";

    public override async Task OnConnectedAsync()
    {
        var userIdClaim = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (Guid.TryParse(userIdClaim, out var userId))
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));

        await base.OnConnectedAsync();
    }
}
