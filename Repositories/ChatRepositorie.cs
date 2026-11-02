using Data;
using Microsoft.EntityFrameworkCore;
using Models.DB;
using Models.Dto;
using Repositories.IRepositories;

namespace Repositories;

public class ChatRepositorie(AppDbContext context) : IChatRepositorie
{
    private readonly AppDbContext _context = context;

    private sealed record ChannelKey(Guid StudentId, Guid DocenteId, Guid CounterpartId, string Kind);

    public async Task<IReadOnlyList<ChatContactDto>> GetContacts(Guid userId, string roleClave)
    {
        var keys = roleClave switch
        {
            "DOCENTE" => await GetDocenteKeys(userId),
            "ESPECIALISTA" => await GetEspecialistaKeys(userId),
            "TUTOR" => await GetTutorKeys(userId),
            _ => []
        };
        keys = keys.Distinct().ToList();
        if (keys.Count == 0)
            return [];

        var studentIds = keys.Select(k => k.StudentId).Distinct().ToArray();
        var userIds = keys.SelectMany(k => new[] { k.DocenteId, k.CounterpartId }).Distinct().ToArray();

        var students = await _context.Student.AsNoTracking()
            .Where(s => studentIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => FullName(s.Name, s.FatherLastName, s.MotherLastName));
        var users = await LoadUserLabels(userIds, studentIds);
        var channels = await _context.ChatChannel.AsNoTracking()
            .Where(c => c.DocenteId == userId || c.CounterpartId == userId)
            .Select(c => new { c.Id, c.StudentId, c.DocenteId, c.CounterpartId })
            .ToListAsync();

        return keys
            .Select(k =>
            {
                var otherId = k.DocenteId == userId ? k.CounterpartId : k.DocenteId;
                var other = users[otherId];
                return new ChatContactDto
                {
                    Kind = k.Kind,
                    StudentId = k.StudentId,
                    StudentName = students[k.StudentId],
                    UserId = otherId,
                    UserName = other.Name,
                    UserRole = other.RoleLabel(k.StudentId),
                    DocenteId = k.DocenteId,
                    CounterpartId = k.CounterpartId,
                    ChannelId = channels.FirstOrDefault(c =>
                        c.StudentId == k.StudentId && c.DocenteId == k.DocenteId && c.CounterpartId == k.CounterpartId)?.Id
                };
            })
            .OrderBy(c => c.StudentName)
            .ThenBy(c => c.UserName)
            .ToList();
    }

    /// <summary>Docente → tutores con cuenta y especialistas de la escuela, por cada alumno de sus grupos.</summary>
    private async Task<List<ChannelKey>> GetDocenteKeys(Guid userId)
    {
        var registrations = await _context.Registration.AsNoTracking()
            .Where(r => r.SchoolYear.Activo && _context.UserGroup.Any(ug =>
                ug.UserId == userId && ug.GroupId == r.GroupId && ug.SchoolYearId == r.SchoolYearId))
            .Select(r => new { r.StudentId, r.Group.SchoolId, r.SchoolYearId })
            .ToListAsync();
        if (registrations.Count == 0)
            return [];

        var studentIds = registrations.Select(r => r.StudentId).Distinct().ToArray();
        var schoolIds = registrations.Select(r => r.SchoolId).Distinct().ToArray();

        var tutors = await _context.Tutor.AsNoTracking()
            .Where(t => studentIds.Contains(t.StudentId) && t.UserId != null && t.User!.Activo)
            .Select(t => new { t.StudentId, UserId = t.UserId!.Value })
            .ToListAsync();
        var specialists = await _context.UserSchool.AsNoTracking()
            .Where(us => schoolIds.Contains(us.SchoolId) && us.User.Activo && us.User.Role.Clave == "ESPECIALISTA")
            .Select(us => new { us.SchoolId, us.SchoolYearId, us.UserId })
            .ToListAsync();

        var keys = tutors
            .Select(t => new ChannelKey(t.StudentId, userId, t.UserId, ChatChannelKind.FamiliaDocente))
            .ToList();
        keys.AddRange(registrations.SelectMany(r => specialists
            .Where(s => s.SchoolId == r.SchoolId && s.SchoolYearId == r.SchoolYearId)
            .Select(s => new ChannelKey(r.StudentId, userId, s.UserId, ChatChannelKind.DocenteEspecialista))));
        return keys;
    }

    /// <summary>Especialista → docentes de los alumnos de las escuelas que tiene asignadas.</summary>
    private async Task<List<ChannelKey>> GetEspecialistaKeys(Guid userId)
    {
        var assignments = await _context.UserSchool.AsNoTracking()
            .Where(us => us.UserId == userId && us.SchoolYear.Activo)
            .Select(us => new { us.SchoolId, us.SchoolYearId })
            .ToListAsync();
        if (assignments.Count == 0)
            return [];

        var schoolIds = assignments.Select(a => a.SchoolId).Distinct().ToArray();
        var registrations = await _context.Registration.AsNoTracking()
            .Where(r => r.SchoolYear.Activo && schoolIds.Contains(r.Group.SchoolId))
            .Select(r => new { r.StudentId, r.GroupId, r.SchoolYearId, r.Group.SchoolId })
            .ToListAsync();
        registrations = registrations
            .Where(r => assignments.Any(a => a.SchoolId == r.SchoolId && a.SchoolYearId == r.SchoolYearId))
            .ToList();

        var docentes = await GetDocentesOfGroups(registrations.Select(r => r.GroupId).Distinct().ToArray());
        return registrations
            .SelectMany(r => docentes
                .Where(d => d.GroupId == r.GroupId && d.SchoolYearId == r.SchoolYearId)
                .Select(d => new ChannelKey(r.StudentId, d.UserId, userId, ChatChannelKind.DocenteEspecialista)))
            .ToList();
    }

    /// <summary>Tutor → docentes del grupo actual de cada uno de sus hijos.</summary>
    private async Task<List<ChannelKey>> GetTutorKeys(Guid userId)
    {
        var studentIds = await _context.Tutor.AsNoTracking()
            .Where(t => t.UserId == userId)
            .Select(t => t.StudentId)
            .ToListAsync();
        if (studentIds.Count == 0)
            return [];

        var registrations = await _context.Registration.AsNoTracking()
            .Where(r => r.SchoolYear.Activo && studentIds.Contains(r.StudentId))
            .Select(r => new { r.StudentId, r.GroupId, r.SchoolYearId })
            .ToListAsync();

        var docentes = await GetDocentesOfGroups(registrations.Select(r => r.GroupId).Distinct().ToArray());
        return registrations
            .SelectMany(r => docentes
                .Where(d => d.GroupId == r.GroupId && d.SchoolYearId == r.SchoolYearId)
                .Select(d => new ChannelKey(r.StudentId, d.UserId, userId, ChatChannelKind.FamiliaDocente)))
            .ToList();
    }

    private async Task<List<(int GroupId, int SchoolYearId, Guid UserId)>> GetDocentesOfGroups(int[] groupIds)
    {
        var rows = await _context.UserGroup.AsNoTracking()
            .Where(ug => groupIds.Contains(ug.GroupId) && ug.User.Activo && ug.User.Role.Clave == "DOCENTE")
            .Select(ug => new { ug.GroupId, ug.SchoolYearId, ug.UserId })
            .ToListAsync();
        return rows.Select(r => (r.GroupId, r.SchoolYearId, r.UserId)).ToList();
    }

    public async Task<IReadOnlyList<ChatChannelDto>> GetChannels(Guid userId)
    {
        var rows = await QueryChannels(userId).ToListAsync();
        return await ToChannelDtos(rows, userId);
    }

    public async Task<ChatChannelDto?> GetChannelDto(int channelId, Guid userId)
    {
        var rows = await QueryChannels(userId).Where(c => c.Id == channelId).ToListAsync();
        return (await ToChannelDtos(rows, userId)).FirstOrDefault();
    }

    private sealed class ChannelRow
    {
        public int Id { get; init; }
        public string Kind { get; init; } = null!;
        public Guid StudentId { get; init; }
        public string StudentName { get; init; } = null!;
        public string? StudentFatherLastName { get; init; }
        public string? StudentMotherLastName { get; init; }
        public Guid OtherUserId { get; init; }
        public string? LastMessage { get; init; }
        public DateTime? LastMessageAt { get; init; }
        public int UnreadCount { get; init; }
    }

    private IQueryable<ChannelRow> QueryChannels(Guid userId) =>
        _context.ChatChannel.AsNoTracking()
            .Where(c => c.DocenteId == userId || c.CounterpartId == userId)
            .OrderByDescending(c => c.LastMessageAt ?? c.CreatedAt)
            .Select(c => new ChannelRow
            {
                Id = c.Id,
                Kind = c.Kind,
                StudentId = c.StudentId,
                StudentName = c.Student.Name,
                StudentFatherLastName = c.Student.FatherLastName,
                StudentMotherLastName = c.Student.MotherLastName,
                OtherUserId = c.DocenteId == userId ? c.CounterpartId : c.DocenteId,
                LastMessage = _context.ChatMessage
                    .Where(m => m.ChannelId == c.Id)
                    .OrderByDescending(m => m.Id)
                    .Select(m => m.Text)
                    .FirstOrDefault(),
                LastMessageAt = c.LastMessageAt,
                UnreadCount = _context.ChatMessage.Count(m =>
                    m.ChannelId == c.Id &&
                    m.SenderId != userId &&
                    (c.DocenteId == userId
                        ? c.DocenteLastReadAt == null || m.CreatedAt > c.DocenteLastReadAt
                        : c.CounterpartLastReadAt == null || m.CreatedAt > c.CounterpartLastReadAt))
            });

    private async Task<List<ChatChannelDto>> ToChannelDtos(List<ChannelRow> rows, Guid userId)
    {
        if (rows.Count == 0)
            return [];

        var users = await LoadUserLabels(
            rows.Select(r => r.OtherUserId).Distinct().ToArray(),
            rows.Select(r => r.StudentId).Distinct().ToArray());

        return rows.Select(r => new ChatChannelDto
        {
            Id = r.Id,
            Kind = r.Kind,
            StudentId = r.StudentId,
            StudentName = FullName(r.StudentName, r.StudentFatherLastName, r.StudentMotherLastName),
            CounterpartUserId = r.OtherUserId,
            CounterpartName = users[r.OtherUserId].Name,
            CounterpartRole = users[r.OtherUserId].RoleLabel(r.StudentId),
            LastMessage = r.LastMessage,
            LastMessageAt = r.LastMessageAt,
            UnreadCount = r.UnreadCount
        }).ToList();
    }

    public async Task<ChatChannel?> GetChannelForUser(int channelId, Guid userId)
    {
        return await _context.ChatChannel
            .FirstOrDefaultAsync(c => c.Id == channelId && (c.DocenteId == userId || c.CounterpartId == userId));
    }

    public async Task<int> GetOrCreateChannel(ChatContactDto contact, Guid userId)
    {
        var existing = await _context.ChatChannel
            .Where(c => c.StudentId == contact.StudentId && c.DocenteId == contact.DocenteId && c.CounterpartId == contact.CounterpartId)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync();
        if (existing.HasValue)
            return existing.Value;

        var channel = new ChatChannel
        {
            Kind = contact.Kind,
            StudentId = contact.StudentId,
            DocenteId = contact.DocenteId,
            CounterpartId = contact.CounterpartId
        };
        _context.ChatChannel.Add(channel);

        try
        {
            await _context.SaveChangesAsync();
            return channel.Id;
        }
        catch (DbUpdateException)
        {
            // Otro participante abrió el mismo canal al mismo tiempo (índice único).
            _context.Entry(channel).State = EntityState.Detached;
            return await _context.ChatChannel
                .Where(c => c.StudentId == contact.StudentId && c.DocenteId == contact.DocenteId && c.CounterpartId == contact.CounterpartId)
                .Select(c => c.Id)
                .FirstAsync();
        }
    }

    public async Task<IReadOnlyList<ChatMessageDto>> GetMessages(int channelId, long? beforeId, int limit)
    {
        var messages = await _context.ChatMessage.AsNoTracking()
            .Where(m => m.ChannelId == channelId && (beforeId == null || m.Id < beforeId))
            .OrderByDescending(m => m.Id)
            .Take(limit)
            .Select(m => new ChatMessageDto
            {
                Id = m.Id,
                ChannelId = m.ChannelId,
                SenderId = m.SenderId,
                SenderName = m.Sender.Name + " " + m.Sender.FatherLastName,
                Text = m.Text,
                CreatedAt = m.CreatedAt
            })
            .ToListAsync();

        messages.Reverse();
        return messages;
    }

    public async Task<ChatMessageDto> AddMessage(ChatChannel channel, Guid senderId, string text)
    {
        var now = DateTime.UtcNow;
        var message = new ChatMessage { ChannelId = channel.Id, SenderId = senderId, Text = text, CreatedAt = now };
        _context.ChatMessage.Add(message);

        channel.LastMessageAt = now;
        // Quien escribe ya leyó todo lo anterior.
        if (channel.DocenteId == senderId) channel.DocenteLastReadAt = now;
        else channel.CounterpartLastReadAt = now;

        await _context.SaveChangesAsync();

        var sender = await _context.User.AsNoTracking()
            .Where(u => u.Id == senderId)
            .Select(u => u.Name + " " + u.FatherLastName)
            .FirstAsync();

        return new ChatMessageDto
        {
            Id = message.Id,
            ChannelId = channel.Id,
            SenderId = senderId,
            SenderName = sender,
            Text = message.Text,
            CreatedAt = now
        };
    }

    public async Task MarkAsRead(ChatChannel channel, Guid userId)
    {
        var now = DateTime.UtcNow;
        if (channel.DocenteId == userId) channel.DocenteLastReadAt = now;
        else channel.CounterpartLastReadAt = now;
        await _context.SaveChangesAsync();
    }

    private sealed record UserLabel(string Name, string RoleClave, string? Especialidad, Dictionary<Guid, string?> Parentesco)
    {
        public string RoleLabel(Guid studentId) => RoleClave switch
        {
            "DOCENTE" => "Docente",
            "ESPECIALISTA" => Especialidad switch
            {
                "PSICOLOGIA" => "Especialista en Psicología",
                "COMUNICACION" => "Especialista en Comunicación",
                "APRENDIZAJE" => "Especialista en Aprendizaje",
                _ => "Especialista"
            },
            "TUTOR" => Parentesco.TryGetValue(studentId, out var p) && !string.IsNullOrWhiteSpace(p)
                ? $"Familia · {p}"
                : "Familia",
            _ => RoleClave
        };
    }

    private async Task<Dictionary<Guid, UserLabel>> LoadUserLabels(Guid[] userIds, Guid[] studentIds)
    {
        var users = await _context.User.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Name, u.FatherLastName, u.MotherLastName, u.Role.Clave, u.Especialidad })
            .ToListAsync();
        var parentescos = await _context.Tutor.AsNoTracking()
            .Where(t => t.UserId != null && userIds.Contains(t.UserId.Value) && studentIds.Contains(t.StudentId))
            .Select(t => new { UserId = t.UserId!.Value, t.StudentId, t.Parentesco })
            .ToListAsync();

        return users.ToDictionary(
            u => u.Id,
            u => new UserLabel(
                FullName(u.Name, u.FatherLastName, u.MotherLastName),
                u.Clave,
                u.Especialidad,
                parentescos
                    .Where(p => p.UserId == u.Id)
                    .GroupBy(p => p.StudentId)
                    .ToDictionary(g => g.Key, g => g.First().Parentesco)));
    }

    private static string FullName(string name, string? fatherLastName, string? motherLastName) =>
        string.Join(" ", new[] { name, fatherLastName, motherLastName }.Where(p => !string.IsNullOrWhiteSpace(p)));
}
