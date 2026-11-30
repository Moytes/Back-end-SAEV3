using Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Models.Request;
using Services;
using System.Security.Claims;

namespace Controllers;

[ApiController]
[Route("api/retroalimentaciones")]
[Authorize(Roles = "ESPECIALISTA,TUTOR")]
public sealed class FamilyFeedbackController(
    FamilyFeedbackService service,
    IHubContext<NotificationsHub> hub,
    ILogger<FamilyFeedbackController> logger) : ControllerBase
{
    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("alumnos/{studentId:guid}")]
    [Authorize(Roles = "ESPECIALISTA")]
    public async Task<IActionResult> History(Guid studentId)
    {
        if (!await service.CanWrite(UserId, studentId)) return Forbid();
        return Ok(new { studentId, studentName = await service.StudentName(studentId), items = await service.History(UserId, studentId) });
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id)
    {
        var row = await service.Detail(id);
        if (row == null) return NotFound();
        if (User.IsInRole("ESPECIALISTA") && row.AuthorId == UserId && await service.CanWrite(UserId, row.StudentId))
            return Ok(row);
        if (User.IsInRole("TUTOR"))
        {
            row.NotificationId = await service.RecipientNotification(id, UserId);
            if (row.NotificationId != null) return Ok(row);
        }
        return NotFound();
    }

    [HttpPost("alumnos/{studentId:guid}")]
    [Authorize(Roles = "ESPECIALISTA")]
    public async Task<IActionResult> Create(Guid studentId, SaveFamilyFeedbackRequest request)
    {
        if (!await service.CanWrite(UserId, studentId)) return Forbid();
        if (!Valid(request) || request.RequestId == Guid.Empty) return BadRequest("Indique título, contenido e identificador de solicitud.");
        try { return Ok(await service.Create(UserId, studentId, request)); }
        catch (FamilyFeedbackException ex) { return StatusCode(ex.Status, ex.Message); }
    }

    [HttpPut("{id:long}")]
    [Authorize(Roles = "ESPECIALISTA")]
    public async Task<IActionResult> Update(long id, SaveFamilyFeedbackRequest request)
    {
        var row = await service.Detail(id);
        if (row == null || row.AuthorId != UserId) return NotFound();
        if (!await service.CanWrite(UserId, row.StudentId)) return Forbid();
        if (!Valid(request)) return BadRequest("Escriba el título y el contenido.");
        try { return Ok(await service.Update(id, UserId, request)); }
        catch (FamilyFeedbackException ex) { return StatusCode(ex.Status, ex.Message); }
    }

    [HttpPost("{id:long}/publicar")]
    [Authorize(Roles = "ESPECIALISTA")]
    public async Task<IActionResult> Publish(long id, PublishFamilyFeedbackRequest request)
    {
        var row = await service.Detail(id);
        if (row == null || row.AuthorId != UserId) return NotFound();
        if (!await service.CanWrite(UserId, row.StudentId)) return Forbid();
        Guid[] recipients;
        try { recipients = await service.Publish(id, UserId, request.Version); }
        catch (FamilyFeedbackException ex) { return StatusCode(ex.Status, ex.Message); }

        // La notificación ya está confirmada en PostgreSQL. Una desconexión no revierte la publicación.
        try
        {
            foreach (var recipient in recipients)
                await hub.Clients.Group(NotificationsHub.UserGroup(recipient)).SendAsync("notificacionesActualizadas");
        }
        catch (Exception)
        {
            logger.LogWarning("No se pudo emitir el aviso en tiempo real de la publicación {FeedbackId}.", id);
        }
        return Ok(new { id, status = "PUBLICADA", destinatarios = recipients.Length });
    }

    private static bool Valid(SaveFamilyFeedbackRequest request) =>
        !string.IsNullOrWhiteSpace(request.Title) && !string.IsNullOrWhiteSpace(request.Body);
}
