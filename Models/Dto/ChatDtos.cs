using System.Text.Json.Serialization;

namespace Models.Dto;

/// <summary>
/// Persona con la que el usuario actual puede abrir un canal sobre un alumno.
/// <see cref="ChannelId"/> viene lleno si el canal ya existe.
/// </summary>
public class ChatContactDto
{
    public string Kind { get; set; } = null!;
    public Guid StudentId { get; set; }
    public string StudentName { get; set; } = null!;
    public Guid UserId { get; set; }
    public string UserName { get; set; } = null!;
    public string UserRole { get; set; } = null!;
    public int? ChannelId { get; set; }

    // Participantes del canal tal como se guardan; uno de los dos es el usuario actual.
    [JsonIgnore] public Guid DocenteId { get; set; }
    [JsonIgnore] public Guid CounterpartId { get; set; }
}

public class ChatChannelDto
{
    public int Id { get; set; }
    public string Kind { get; set; } = null!;
    public Guid StudentId { get; set; }
    public string StudentName { get; set; } = null!;
    public Guid CounterpartUserId { get; set; }
    public string CounterpartName { get; set; } = null!;
    public string CounterpartRole { get; set; } = null!;
    public string? LastMessage { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int UnreadCount { get; set; }
}

public class ChatMessageDto
{
    public long Id { get; set; }
    public int ChannelId { get; set; }
    public Guid SenderId { get; set; }
    public string SenderName { get; set; } = null!;
    public string Text { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}
