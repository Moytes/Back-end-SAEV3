using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using Services.IServices;
using System.Data;
using System.Net;

namespace Services;

public sealed class NotificationDeliveryOptions
{
    public bool EmailEnabled { get; set; }
    public string PublicUrl { get; set; } = "";
}

public sealed class NotificationEmailWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationDeliveryOptions> options,
    ILogger<NotificationEmailWorker> logger) : BackgroundService
{
    private readonly NotificationDeliveryOptions settings = options.Value;
    private const int MaxAttempts = 6;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.EmailEnabled) return;
        if (!Uri.TryCreate(settings.PublicUrl, UriKind.Absolute, out var publicUrl)
            || (publicUrl.Scheme != "https" && !(publicUrl.Scheme == "http" && publicUrl.IsLoopback)))
        {
            logger.LogError("Configure Notifications:PublicUrl con la URL pública HTTPS para enviar los avisos.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await DeliverOne(publicUrl, stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                logger.LogWarning("No se pudo procesar la cola de avisos por correo. Se reintentará.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private sealed class Delivery
    {
        public long Id { get; set; }
        public int NotificationId { get; set; }
        public int Attempts { get; set; }
        public Guid LeaseId { get; set; }
        public string Email { get; set; } = "";
        public string Name { get; set; } = "";
        public string DestinationUrl { get; set; } = "";
        public bool Authorized { get; set; }
    }

    private async Task<bool> DeliverOne(Uri publicUrl, CancellationToken token)
    {
        using var scope = scopeFactory.CreateScope();
        var connection = (NpgsqlConnection)scope.ServiceProvider.GetRequiredService<IDbConnection>();
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notification_email_outbox SET status='FALLIDA',lease_id=NULL,locked_until=NULL,last_error='LeaseExpired'
            WHERE attempts>=@MaxAttempts AND status='ENVIANDO' AND locked_until<now()
            """, new { MaxAttempts }, cancellationToken: token));
        var leaseId = Guid.NewGuid();
        var item = await connection.QueryFirstOrDefaultAsync<Delivery>(new CommandDefinition("""
            WITH candidate AS (
                SELECT id FROM notification_email_outbox
                WHERE attempts<@MaxAttempts AND (
                    (status='PENDIENTE' AND next_attempt_at<=now())
                    OR (status='ENVIANDO' AND locked_until<now()))

                ORDER BY next_attempt_at,id FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE notification_email_outbox o SET status='ENVIANDO',lease_id=@LeaseId,
                locked_until=now()+interval '2 minutes',attempts=attempts+1
            FROM candidate c WHERE o.id=c.id RETURNING o.id,o.notification_id,o.attempts,o.lease_id
            """, new { LeaseId = leaseId, MaxAttempts }, cancellationToken: token));
        if (item == null) return false;
        var recipient = await connection.QueryFirstOrDefaultAsync<Delivery>(new CommandDefinition("""
            SELECT u.email,u.name,n.destination_url,
                   (u.activo AND r.clave='TUTOR' AND f.status='PUBLICADA'
                    AND EXISTS (SELECT 1 FROM tutor t WHERE t.user_id=u.id AND t.student_id=f.student_id)) authorized
            FROM notification n JOIN "user" u ON u.id=n.user_id JOIN role r ON r.id=u.role_id
            JOIN family_feedback f ON f.id=n.feedback_id WHERE n.id=@NotificationId
            """, new { item.NotificationId }, cancellationToken: token));
        if (recipient == null || !recipient.Authorized || string.IsNullOrWhiteSpace(recipient.Email))
        {
            await Finish(connection, item, "CANCELADA", null, token);
            return true;
        }
        try
        {
            var link = WebUtility.HtmlEncode(new Uri(publicUrl, recipient.DestinationUrl).AbsoluteUri);
            var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            await sender.SendAsync(recipient.Email, recipient.Name, "Nueva retroalimentación disponible en SiembraEdu",
                $"""<p>Tienes una nueva retroalimentación disponible en SiembraEdu.</p><p><a href="{link}">Entrar a SiembraEdu</a></p><p>Inicia sesión para consultar el contenido.</p>""", timeout.Token);
            await Finish(connection, item, "ENVIADA", null, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Se conserva solo el tipo del error, sin direcciones, credenciales ni contenido.
            await Finish(connection, item, item.Attempts >= MaxAttempts ? "FALLIDA" : "PENDIENTE", ex.GetType().Name, token);
            logger.LogWarning("Falló un envío de notificación. Intento {Attempt} de {MaxAttempts}.", item.Attempts, MaxAttempts);
        }
        return true;
    }

    private static Task<int> Finish(NpgsqlConnection connection, Delivery item, string status, string? error, CancellationToken token) =>
        connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notification_email_outbox SET status=@Status,locked_until=NULL,lease_id=NULL,
                sent_at=CASE WHEN @Status='ENVIADA' THEN now() ELSE sent_at END,last_error=@Error,
                next_attempt_at=now()+make_interval(secs=>LEAST(3600,30*power(2,LEAST(attempts,7)))::int)
            WHERE id=@Id AND lease_id=@LeaseId
            """, new { item.Id, item.LeaseId, Status = status, Error = error }, cancellationToken: token));
}
