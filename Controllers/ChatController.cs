using Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Models.Request;
using Repositories.IRepositories;
using Services;
using System.Security.Claims;

namespace Controllers;

/// <summary>
/// Módulo de chat (RQF06): canales docente↔especialista y familia↔docente, siempre
/// sobre un alumno. Cada canal solo es accesible para sus dos participantes.
/// </summary>
[ApiController]
[Route("api/chat")]
[Produces("application/json")]
[Authorize(Roles = "DOCENTE, ESPECIALISTA, TUTOR")]
public class ChatController(
    IChatRepositorie chatRepositorie,
    IHubContext<ChatHub> hubContext,
    ChatNotifier chatNotifier) : ControllerBase
{
    private const int MaxPageSize = 100;

    private readonly IChatRepositorie _chatRepositorie = chatRepositorie;
    private readonly IHubContext<ChatHub> _hubContext = hubContext;
    private readonly ChatNotifier _chatNotifier = chatNotifier;

    /// <summary>Conversaciones del usuario, la más reciente primero, con mensajes sin leer.</summary>
    [HttpGet("canales")]
    public async Task<IActionResult> GetChannels()
    {
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        return Ok(await _chatRepositorie.GetChannels(userId.Value));
    }

    /// <summary>Con quién puede abrir conversación el usuario, por alumno.</summary>
    [HttpGet("contactos")]
    public async Task<IActionResult> GetContacts()
    {
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        return Ok(await _chatRepositorie.GetContacts(userId.Value, GetCurrentRole()));
    }

    /// <summary>Abre (o recupera) el canal con un contacto permitido.</summary>
    [HttpPost("canales")]
    public async Task<IActionResult> OpenChannel([FromBody] OpenChatChannelRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        var contacts = await _chatRepositorie.GetContacts(userId.Value, GetCurrentRole());
        var contact = contacts.FirstOrDefault(c => c.StudentId == request.StudentId && c.UserId == request.UserId);
        if (contact == null)
            return StatusCode(StatusCodes.Status403Forbidden, "No tienes permitido abrir una conversación con esa persona sobre este alumno.");

        var channelId = await _chatRepositorie.GetOrCreateChannel(contact, userId.Value);
        return Ok(await _chatRepositorie.GetChannelDto(channelId, userId.Value));
    }

    /// <summary>Historial del canal en orden cronológico. Paginar hacia atrás con beforeId.</summary>
    [HttpGet("canales/{id:int}/mensajes")]
    public async Task<IActionResult> GetMessages(int id, [FromQuery] long? beforeId = null, [FromQuery] int limit = 50)
    {
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        var channel = await _chatRepositorie.GetChannelForUser(id, userId.Value);
        if (channel == null) return NotFound("Conversación no encontrada.");

        return Ok(await _chatRepositorie.GetMessages(id, beforeId, Math.Clamp(limit, 1, MaxPageSize)));
    }

    [HttpPost("canales/{id:int}/mensajes")]
    public async Task<IActionResult> SendMessage(int id, [FromBody] SendChatMessageRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var text = request.Text.Trim();
        if (text.Length == 0)
            return BadRequest("El mensaje no puede estar vacío.");

        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        var channel = await _chatRepositorie.GetChannelForUser(id, userId.Value);
        if (channel == null) return NotFound("Conversación no encontrada.");

        var message = await _chatRepositorie.AddMessage(channel, userId.Value, text);

        // Se entrega a ambos participantes: al destinatario y a las otras pestañas del remitente.
        await _hubContext.Clients
            .Groups(ChatHub.UserGroup(channel.DocenteId), ChatHub.UserGroup(channel.CounterpartId))
            .SendAsync(ChatHub.MessageEvent, message);

        // Aviso en la campana del destinatario (no bloquea el envío si falla).
        await _chatNotifier.NotifyNewMessage(channel, userId.Value);

        return Ok(message);
    }

    [HttpPost("canales/{id:int}/leido")]
    public async Task<IActionResult> MarkAsRead(int id)
    {
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        var channel = await _chatRepositorie.GetChannelForUser(id, userId.Value);
        if (channel == null) return NotFound("Conversación no encontrada.");

        await _chatRepositorie.MarkAsRead(channel, userId.Value);
        return Ok("Conversación marcada como leída.");
    }

    private Guid? GetCurrentUserId()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(userIdClaim, out var userId) ? userId : null;
    }

    private string GetCurrentRole() => User.FindFirst(ClaimTypes.Role)?.Value ?? "";
}
