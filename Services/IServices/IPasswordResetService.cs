namespace Services.IServices;

public interface IPasswordResetService
{
    int CodeExpirationMinutes { get; }

    /// <summary>
    /// Genera y envía un código si el correo pertenece a un usuario activo. No revela
    /// si el correo existe: el llamador responde lo mismo en todos los casos.
    /// </summary>
    Task RequestCode(string email, CancellationToken cancellationToken = default);

    /// <summary>Comprueba el código sin consumirlo (cuenta como intento si falla).</summary>
    Task<bool> VerifyCode(string email, string code);

    /// <summary>Valida y consume el código, y actualiza la contraseña.</summary>
    Task<bool> ResetPassword(string email, string code, string newPassword);
}
