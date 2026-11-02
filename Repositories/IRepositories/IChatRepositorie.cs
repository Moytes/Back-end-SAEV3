using Models.DB;
using Models.Dto;

namespace Repositories.IRepositories;

public interface IChatRepositorie
{
    /// <summary>
    /// Personas con las que el usuario puede abrir un canal, derivadas de las relaciones
    /// del ciclo escolar activo (grupo del docente, tutor del alumno, escuela del especialista).
    /// </summary>
    Task<IReadOnlyList<ChatContactDto>> GetContacts(Guid userId, string roleClave);

    Task<IReadOnlyList<ChatChannelDto>> GetChannels(Guid userId);
    Task<ChatChannelDto?> GetChannelDto(int channelId, Guid userId);

    /// <summary>Devuelve el canal solo si el usuario participa en él.</summary>
    Task<ChatChannel?> GetChannelForUser(int channelId, Guid userId);

    /// <summary>Busca o crea el canal para un contacto ya validado.</summary>
    Task<int> GetOrCreateChannel(ChatContactDto contact, Guid userId);

    Task<IReadOnlyList<ChatMessageDto>> GetMessages(int channelId, long? beforeId, int limit);
    Task<ChatMessageDto> AddMessage(ChatChannel channel, Guid senderId, string text);
    Task MarkAsRead(ChatChannel channel, Guid userId);
}
