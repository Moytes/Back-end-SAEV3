namespace Services;

/// <summary>
/// Configuración SMTP (sección "Email"). Las credenciales nunca van en el repo:
/// en local se cargan con user-secrets y en Azure como variables de entorno
/// (Email__Username, Email__Password, ...).
/// </summary>
public class EmailOptions
{
    public const string SectionName = "Email";

    public string SmtpHost { get; set; } = "smtp.gmail.com";
    public int SmtpPort { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "SiembraEdu";
}
