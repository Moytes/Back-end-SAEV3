using Dapper;
using Npgsql;
using System.Data;

namespace Services;

public sealed class FamilyFeedbackRow
{
    public long Id { get; set; }
    public Guid StudentId { get; set; }
    public Guid AuthorId { get; set; }
    public string StudentName { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Status { get; set; } = "";
    public int Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? NotificationId { get; set; }
}

public sealed class FamilyFeedbackException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class FamilyFeedbackService(IDbConnection connection)
{
    private NpgsqlConnection Connection => (NpgsqlConnection)connection;

    // El alcance se resuelve con las asignaciones del ciclo activo y la escuela del alumno.
    public Task<bool> CanWrite(Guid userId, Guid studentId) => connection.ExecuteScalarAsync<bool>("""
        SELECT EXISTS (
            SELECT 1 FROM registration r JOIN "group" g ON g.id=r.group_id
            JOIN school_year y ON y.id=r.school_year_id AND y.activo
            JOIN user_school us ON us.school_id=g.school_id AND us.school_year_id=r.school_year_id
            JOIN "user" u ON u.id=us.user_id AND u.activo
            JOIN role rol ON rol.id=u.role_id AND rol.clave='ESPECIALISTA'
            WHERE r.student_id=@StudentId AND us.user_id=@UserId
        )
        """, new { UserId = userId, StudentId = studentId });

    public Task<string?> StudentName(Guid studentId) => connection.QueryFirstOrDefaultAsync<string>(
        """SELECT concat_ws(' ',name,father_last_name,mother_last_name) FROM student WHERE id=@StudentId""",
        new { StudentId = studentId });

    public async Task<IEnumerable<FamilyFeedbackRow>> History(Guid userId, Guid studentId)
    {
        return await connection.QueryAsync<FamilyFeedbackRow>("""
            SELECT f.*,concat_ws(' ',u.name,u.father_last_name) author_name
            FROM family_feedback f JOIN "user" u ON u.id=f.author_id
            WHERE f.student_id=@StudentId AND f.author_id=@UserId ORDER BY f.created_at DESC,f.id DESC
            """, new { StudentId = studentId, UserId = userId });
    }

    public Task<FamilyFeedbackRow?> Detail(long id) => connection.QueryFirstOrDefaultAsync<FamilyFeedbackRow>("""
        SELECT f.*,concat_ws(' ',s.name,s.father_last_name,s.mother_last_name) student_name,
               concat_ws(' ',u.name,u.father_last_name) author_name
        FROM family_feedback f JOIN student s ON s.id=f.student_id JOIN "user" u ON u.id=f.author_id
        WHERE f.id=@Id
        """, new { Id = id });

    public Task<int?> RecipientNotification(long feedbackId, Guid userId) =>
        connection.QueryFirstOrDefaultAsync<int?>("""
            SELECT n.id FROM notification n
            JOIN family_feedback f ON f.id=n.feedback_id AND f.status='PUBLICADA'
            JOIN "user" u ON u.id=n.user_id AND u.activo
            JOIN role rol ON rol.id=u.role_id AND rol.clave='TUTOR'
            WHERE n.feedback_id=@FeedbackId AND n.user_id=@UserId
            AND EXISTS (SELECT 1 FROM tutor t WHERE t.user_id=@UserId AND t.student_id=f.student_id)
            """, new { FeedbackId = feedbackId, UserId = userId });

    public async Task<FamilyFeedbackRow> Create(Guid userId, Guid studentId, Models.Request.SaveFamilyFeedbackRequest request)
    {
        if (Connection.State != ConnectionState.Open) await Connection.OpenAsync();
        await using var tx = await Connection.BeginTransactionAsync();
        var id = await connection.ExecuteScalarAsync<long>("""
            INSERT INTO family_feedback(student_id,author_id,title,body,request_id)
            VALUES (@StudentId,@UserId,@Title,@Body,@RequestId)
            ON CONFLICT (author_id,request_id) DO UPDATE SET request_id=family_feedback.request_id
            RETURNING id
            """, new { StudentId = studentId, UserId = userId, Title = request.Title.Trim(), Body = request.Body.Trim(), request.RequestId }, tx);
        var row = await connection.QuerySingleAsync<FamilyFeedbackRow>("SELECT * FROM family_feedback WHERE id=@Id", new { Id = id }, tx);
        if (row.StudentId != studentId)
            throw new FamilyFeedbackException(409, "La solicitud ya se utilizó para otro alumno.");
        await connection.ExecuteAsync("""
            INSERT INTO feedback_audit(feedback_id,actor_id,action)
            SELECT @Id,@UserId,'CREAR_BORRADOR'
            WHERE NOT EXISTS (SELECT 1 FROM feedback_audit WHERE feedback_id=@Id AND action='CREAR_BORRADOR')
            """, new { Id = id, UserId = userId }, tx);
        await tx.CommitAsync();
        return row;
    }

    public async Task<FamilyFeedbackRow> Update(long id, Guid userId, Models.Request.SaveFamilyFeedbackRequest request)
    {
        if (Connection.State != ConnectionState.Open) await Connection.OpenAsync();
        await using var tx = await Connection.BeginTransactionAsync();
        var row = await connection.QueryFirstOrDefaultAsync<FamilyFeedbackRow>(
            "SELECT * FROM family_feedback WHERE id=@Id FOR UPDATE", new { Id = id }, tx);
        if (row == null || row.AuthorId != userId) throw new FamilyFeedbackException(404, "Retroalimentación no encontrada.");
        if (row.Status != "BORRADOR" || row.Version != request.Version)
            throw new FamilyFeedbackException(409, "El registro cambió o ya está publicado. Recargue la página.");
        row = await connection.QuerySingleAsync<FamilyFeedbackRow>("""
            UPDATE family_feedback SET title=@Title,body=@Body,version=version+1,updated_at=now()
            WHERE id=@Id RETURNING *
            """, new { Id = id, Title = request.Title.Trim(), Body = request.Body.Trim() }, tx);
        await connection.ExecuteAsync("INSERT INTO feedback_audit(feedback_id,actor_id,action) VALUES (@Id,@UserId,'GUARDAR_BORRADOR')",
            new { Id = id, UserId = userId }, tx);
        await tx.CommitAsync();
        return row;
    }

    public async Task<Guid[]> Publish(long id, Guid userId, int version)
    {
        if (Connection.State != ConnectionState.Open) await Connection.OpenAsync();
        await using var tx = await Connection.BeginTransactionAsync();
        var row = await connection.QueryFirstOrDefaultAsync<FamilyFeedbackRow>(
            "SELECT * FROM family_feedback WHERE id=@Id FOR UPDATE", new { Id = id }, tx);
        if (row == null || row.AuthorId != userId) throw new FamilyFeedbackException(404, "Retroalimentación no encontrada.");
        // Repetir la publicación confirmada no genera nuevos avisos.
        if (row.Status == "PUBLICADA") return [];
        if (row.Version != version) throw new FamilyFeedbackException(409, "El borrador cambió. Recargue antes de publicar.");
        var recipients = (await connection.QueryAsync<Guid>("""
            SELECT DISTINCT u.id FROM tutor t JOIN "user" u ON u.id=t.user_id AND u.activo
            JOIN role r ON r.id=u.role_id AND r.clave='TUTOR' WHERE t.student_id=@StudentId
            """, new { row.StudentId }, tx)).ToArray();
        if (recipients.Length == 0)
            throw new FamilyFeedbackException(409, "El alumno no tiene tutores con cuenta activa. Vincule una cuenta antes de publicar.");
        await connection.ExecuteAsync("""
            UPDATE family_feedback SET status='PUBLICADA',published_at=now(),updated_at=now(),version=version+1 WHERE id=@Id
            """, new { Id = id }, tx);
        foreach (var recipient in recipients)
        {
            var notificationId = await connection.ExecuteScalarAsync<int>("""
                INSERT INTO notification(title,message,type,read,destination_url,created_at,user_id,feedback_id)
                VALUES ('Nueva retroalimentación disponible','Un especialista publicó una retroalimentación para tu familia.',
                        0,false,@Url,now(),@Recipient,@Id) RETURNING id
                """, new { Id = id, Recipient = recipient, Url = $"/retroalimentacion/{id}" }, tx);
            await connection.ExecuteAsync("INSERT INTO notification_email_outbox(notification_id) VALUES (@NotificationId)",
                new { NotificationId = notificationId }, tx);
        }
        await connection.ExecuteAsync("INSERT INTO feedback_audit(feedback_id,actor_id,action) VALUES (@Id,@UserId,'PUBLICAR')",
            new { Id = id, UserId = userId }, tx);
        await tx.CommitAsync();
        return recipients;
    }
}
