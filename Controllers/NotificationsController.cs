using Dapper;
using Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using System.Data;
using System.Security.Claims;

namespace Controllers;

[ApiController]
[Route("api/notificaciones")]
[Authorize]
public sealed class NotificationsController(IDbConnection connection, IHubContext<NotificationsHub> hub) : ControllerBase
{
    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> History([FromQuery] int page = 1)
    {
        if (page < 1 || page > 100000) return BadRequest("Página inválida.");
        const int pageSize = 20;
        using var result = await connection.QueryMultipleAsync("""
            SELECT id,title,message,read,read_at,created_at,destination_url FROM notification
            WHERE user_id=@UserId ORDER BY created_at DESC,id DESC LIMIT @PageSize OFFSET @Offset;
            SELECT count(*) total,count(*) FILTER (WHERE NOT read) unread FROM notification WHERE user_id=@UserId;
            """, new { UserId, PageSize = pageSize, Offset = (page - 1) * pageSize });
        var items = (await result.ReadAsync()).ToList();
        var counts = await result.ReadSingleAsync();
        return Ok(new { items, counts.total, counts.unread, page, pageSize });
    }

    [HttpPost("{id:int}/leida")]
    public async Task<IActionResult> MarkRead(int id)
    {
        var count = await connection.ExecuteAsync("""
            UPDATE notification SET read=true,read_at=COALESCE(read_at,now()) WHERE id=@Id AND user_id=@UserId
            """, new { Id = id, UserId });
        if (count == 0) return NotFound();
        // Todas las pestañas del destinatario actualizan el contador.
        try { await hub.Clients.Group(NotificationsHub.UserGroup(UserId)).SendAsync("notificacionesActualizadas"); }
        catch (Exception) { /* El estado de lectura persistió y se recupera al consultar. */ }
        return Ok(new { id, read = true });
    }
}
