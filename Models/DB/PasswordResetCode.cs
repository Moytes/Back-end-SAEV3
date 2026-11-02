namespace Models.DB;

/// <summary>
/// Código temporal de recuperación de contraseña (RQF04). Solo se guarda el hash
/// del código; deja de ser válido al usarse, al expirar o al agotar intentos.
/// </summary>
public class PasswordResetCode
{
    public int Id { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string CodeHash { get; set; } = null!;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
