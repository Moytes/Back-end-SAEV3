using Data;
using Microsoft.EntityFrameworkCore;
using Models.DB;
using Repositories.IRepositories;
using Services.IServices;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Services;

public class PasswordResetService(
    AppDbContext context,
    IUserRepositorie userRepositorie,
    IPasswordHashService passwordHashService,
    IEmailSender emailSender,
    IConfiguration configuration,
    ILogger<PasswordResetService> logger) : IPasswordResetService
{
    private const int MaxAttempts = 5;
    // Evita que se use el endpoint para inundar de correos a un usuario.
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    private readonly AppDbContext _context = context;
    private readonly IUserRepositorie _userRepositorie = userRepositorie;
    private readonly IPasswordHashService _passwordHashService = passwordHashService;
    private readonly IEmailSender _emailSender = emailSender;
    private readonly IConfiguration _configuration = configuration;
    private readonly ILogger<PasswordResetService> _logger = logger;

    public int CodeExpirationMinutes => _configuration.GetValue("PasswordReset:CodeExpirationMinutes", 10);

    public async Task RequestCode(string email, CancellationToken cancellationToken = default)
    {
        var user = await _userRepositorie.GetUserByEmail(email.Trim());
        if (user == null || !user.Activo)
            return;

        var now = DateTime.UtcNow;
        var lastCode = await _context.PasswordResetCode
            .Where(c => c.UserId == user.Id)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (lastCode != null && now - lastCode.CreatedAt < ResendCooldown)
            return;

        // Solo un código vigente por usuario: al pedir uno nuevo se invalidan los anteriores.
        await InvalidatePendingCodes(user.Id, now);

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        _context.PasswordResetCode.Add(new PasswordResetCode
        {
            UserId = user.Id,
            CodeHash = HashCode(code),
            ExpiresAt = now.AddMinutes(CodeExpirationMinutes),
            CreatedAt = now
        });
        await _context.SaveChangesAsync(cancellationToken);

        try
        {
            await _emailSender.SendAsync(
                user.Email,
                user.Name,
                "Código para restablecer tu contraseña · SiembraEdu",
                BuildCodeEmail(user.Name, code),
                cancellationToken);
        }
        catch (Exception ex)
        {
            // No se propaga: la respuesta al cliente debe ser la misma exista o no el correo.
            _logger.LogError(ex, "No se pudo enviar el código de recuperación al usuario {UserId}.", user.Id);
        }
    }

    public async Task<bool> VerifyCode(string email, string code)
    {
        var (_, resetCode) = await FindValidCode(email, code);
        return resetCode != null;
    }

    public async Task<bool> ResetPassword(string email, string code, string newPassword)
    {
        var (user, resetCode) = await FindValidCode(email, code);
        if (user == null || resetCode == null)
            return false;

        var now = DateTime.UtcNow;
        var newHash = _passwordHashService.HashPassword(newPassword, out var newSalt);
        var result = await _userRepositorie.UpdatePassword(user.Id, newHash, newSalt);
        if (!result.IsSuccess)
            return false;

        resetCode.UsedAt = now;
        await InvalidatePendingCodes(user.Id, now);
        await _context.SaveChangesAsync();

        try
        {
            await _emailSender.SendAsync(
                user.Email,
                user.Name,
                "Tu contraseña fue actualizada · SiembraEdu",
                BuildPasswordChangedEmail(user.Name));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo enviar la confirmación de cambio de contraseña al usuario {UserId}.", user.Id);
        }

        return true;
    }

    /// <summary>
    /// Busca el código vigente del usuario y lo compara. Un fallo suma un intento;
    /// al llegar a <see cref="MaxAttempts"/> el código queda inservible.
    /// </summary>
    private async Task<(User? user, PasswordResetCode? code)> FindValidCode(string email, string code)
    {
        var user = await _userRepositorie.GetUserByEmail(email.Trim());
        if (user == null || !user.Activo)
            return (null, null);

        var now = DateTime.UtcNow;
        var resetCode = await _context.PasswordResetCode
            .Where(c => c.UserId == user.Id && c.UsedAt == null && c.ExpiresAt > now && c.Attempts < MaxAttempts)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync();
        if (resetCode == null)
            return (user, null);

        var matches = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(HashCode(code.Trim())),
            Encoding.UTF8.GetBytes(resetCode.CodeHash));
        if (!matches)
        {
            resetCode.Attempts++;
            await _context.SaveChangesAsync();
            return (user, null);
        }

        return (user, resetCode);
    }

    private async Task InvalidatePendingCodes(Guid userId, DateTime now)
    {
        await _context.PasswordResetCode
            .Where(c => c.UserId == userId && c.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now));
    }

    /// <summary>
    /// HMAC con la llave del JWT: un código de 6 dígitos con SHA-256 simple se revierte
    /// por fuerza bruta en segundos si la tabla llegara a filtrarse.
    /// </summary>
    private string HashCode(string code)
    {
        var key = Encoding.UTF8.GetBytes(_configuration["Jwt:SecretKey"]!);
        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(code)));
    }

    private string BuildCodeEmail(string name, string code) => $"""
        <div style="font-family:Arial,sans-serif;max-width:480px;margin:auto;color:#1f2937">
          <h2 style="color:#2f855a">Recuperación de contraseña</h2>
          <p>Hola {WebUtility.HtmlEncode(name)},</p>
          <p>Recibimos una solicitud para restablecer la contraseña de tu cuenta en SiembraEdu. Usa este código:</p>
          <p style="font-size:32px;font-weight:bold;letter-spacing:8px;text-align:center;background:#f0fdf4;padding:16px;border-radius:8px">{code}</p>
          <p>El código es válido durante <strong>{CodeExpirationMinutes} minutos</strong> y solo puede usarse una vez.</p>
          <p style="color:#6b7280;font-size:13px">Si no solicitaste este cambio, ignora este correo; tu contraseña seguirá siendo la misma.</p>
        </div>
        """;

    private static string BuildPasswordChangedEmail(string name) => $"""
        <div style="font-family:Arial,sans-serif;max-width:480px;margin:auto;color:#1f2937">
          <h2 style="color:#2f855a">Contraseña actualizada</h2>
          <p>Hola {WebUtility.HtmlEncode(name)},</p>
          <p>La contraseña de tu cuenta en SiembraEdu se restableció correctamente.</p>
          <p style="color:#6b7280;font-size:13px">Si no fuiste tú, contacta de inmediato al administrador de tu centro educativo.</p>
        </div>
        """;
}
