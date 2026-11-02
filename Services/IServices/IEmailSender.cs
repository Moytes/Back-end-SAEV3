namespace Services.IServices;

public interface IEmailSender
{
    /// <summary>
    /// Envía un correo HTML. Lanza excepción si el envío falla, para que cada
    /// llamador decida si el error se propaga o solo se registra.
    /// </summary>
    Task SendAsync(string toEmail, string toName, string subject, string htmlBody, CancellationToken cancellationToken = default);
}
