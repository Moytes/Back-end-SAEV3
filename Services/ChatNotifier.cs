using Dapper;
using Hubs;
using Microsoft.AspNetCore.SignalR;
using Models.DB;
using System.Data;

namespace Services;

/// <summary>
/// Avisa al destinatario de un mensaje de chat (por ejemplo, al especialista cuando el docente le
/// escribe). Si ya tiene un aviso de chat sin leer, lo reutiliza para no llenar el historial.
/// </summary>
public sealed class ChatNotifier(
    IDbConnection connection,
    IHubContext<NotificationsHub> hub,
    ILogger<ChatNotifier> logger)
{
    public const string ChatUrl = "/chat";
    public const string Title = "Nuevo mensaje en el chat";
    public const string Text = "Tienes mensajes nuevos sin leer en tus conversaciones.";

    /// <summary>Participante del canal que no envió el mensaje.</summary>
    public static Guid RecipientOf(ChatChannel channel, Guid senderId) =>
        senderId == channel.DocenteId ? channel.CounterpartId : channel.DocenteId;

    /// <summary>Crea o refresca el aviso del destinatario. Devuelve true si se creó uno nuevo.</summary>
    public static async Task<bool> Upsert(IDbConnection connection, Guid recipientId)
    {
        var refreshed = await connection.ExecuteAsync("""
            UPDATE notification SET created_at=now()
            WHERE user_id=@UserId AND NOT read AND destination_url=@Url AND feedback_id IS NULL
            """, new { UserId = recipientId, Url = ChatUrl });
        if (refreshed > 0) return false;

        await connection.ExecuteAsync("""
            INSERT INTO notification(title,message,type,read,destination_url,created_at,user_id)
            VALUES (@Title,@Text,0,false,@Url,now(),@UserId)
            """, new { Title, Text, Url = ChatUrl, UserId = recipientId });
        return true;
    }

    /// <summary>El aviso nunca debe impedir que el mensaje se envíe: los fallos solo se registran.</summary>
    public async Task NotifyNewMessage(ChatChannel channel, Guid senderId)
    {
        var recipient = RecipientOf(channel, senderId);
        try
        {
            await Upsert(connection, recipient);
            await hub.Clients.Group(NotificationsHub.UserGroup(recipient)).SendAsync("notificacionesActualizadas");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo avisar del mensaje del canal {ChannelId}.", channel.Id);
        }
    }
}
