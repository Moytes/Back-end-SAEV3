using Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SIAEV2.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261119090000_AddFeedbackNotifications")]
public class AddFeedbackNotifications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(AddFeedbackNotifications).Assembly
            .GetManifestResourceStream("SIAE-V2.Scripts.20261119090000_AddFeedbackNotifications.sql")
            ?? throw new InvalidOperationException("No se encontró la migración de notificaciones.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Conserve el historial de retroalimentación y notificaciones.");
}
