namespace Models.DB;

public static class ChatChannelKind
{
    public const string DocenteEspecialista = "DOCENTE_ESPECIALISTA";
    public const string FamiliaDocente = "FAMILIA_DOCENTE";
}

/// <summary>
/// Canal de chat 1 a 1 sobre un alumno (RQF06). Siempre participa un docente; la
/// contraparte es un especialista o el tutor (padre de familia) según <see cref="Kind"/>.
/// </summary>
public class ChatChannel
{
    public int Id { get; set; }
    public string Kind { get; set; } = null!;

    public Guid StudentId { get; set; }
    public Student Student { get; set; } = null!;

    public Guid DocenteId { get; set; }
    public User Docente { get; set; } = null!;

    public Guid CounterpartId { get; set; }
    public User Counterpart { get; set; } = null!;

    public DateTime? DocenteLastReadAt { get; set; }
    public DateTime? CounterpartLastReadAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ChatMessage
{
    public long Id { get; set; }

    public int ChannelId { get; set; }
    public ChatChannel Channel { get; set; } = null!;

    public Guid SenderId { get; set; }
    public User Sender { get; set; } = null!;

    public string Text { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
