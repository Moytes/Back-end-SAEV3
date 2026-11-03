using Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SIAEV2.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AppDbContext))]
    [Migration("20260811050000_MergeEspecialistaRoles")]
    public partial class MergeEspecialistaRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // La separación en 3 roles (ESPECIALISTA_COM/PSI/APR) nunca tradujo en una
            // diferencia real de permisos: cada endpoint clínico que se restringió a un solo
            // tipo de especialista terminó necesitando abrirse a los 3. Se unifica en un solo
            // rol; la especialidad (para la pantalla de inicio por defecto, no para
            // autorización) pasa a vivir en user.especialidad.
            migrationBuilder.AddColumn<string>(
                name: "especialidad",
                table: "user",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(
                "ALTER TABLE \"user\" ADD CONSTRAINT \"ck_user_especialidad\" " +
                "CHECK (especialidad IN ('PSICOLOGIA', 'COMUNICACION', 'APRENDIZAJE'));");

            migrationBuilder.Sql("UPDATE \"user\" SET especialidad = 'COMUNICACION' WHERE role_id = 4;");
            migrationBuilder.Sql("UPDATE \"user\" SET especialidad = 'PSICOLOGIA' WHERE role_id = 5;");
            migrationBuilder.Sql("UPDATE \"user\" SET especialidad = 'APRENDIZAJE' WHERE role_id = 6;");
            migrationBuilder.Sql("UPDATE \"user\" SET role_id = 5 WHERE role_id IN (4, 6);");

            // SQL directo en vez de UpdateData/DeleteData: esta migración no tiene .Designer.cs,
            // así que EF no tiene un modelo de "role" del que deducir tipos y no genera el SQL.
            migrationBuilder.Sql("UPDATE role SET clave = 'ESPECIALISTA', nombre = 'Especialista' WHERE id = 5;");
            migrationBuilder.Sql("DELETE FROM role WHERE id IN (4, 6);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "INSERT INTO role (id, clave, nombre) VALUES " +
                "(4, 'ESPECIALISTA_COM', 'Especialista en Comunicación'), " +
                "(6, 'ESPECIALISTA_APR', 'Especialista en Aprendizaje');");
            migrationBuilder.Sql("UPDATE role SET clave = 'ESPECIALISTA_PSI', nombre = 'Especialista en Psicología' WHERE id = 5;");

            migrationBuilder.Sql("UPDATE \"user\" SET role_id = 4 WHERE especialidad = 'COMUNICACION';");
            migrationBuilder.Sql("UPDATE \"user\" SET role_id = 6 WHERE especialidad = 'APRENDIZAJE';");

            migrationBuilder.Sql("ALTER TABLE \"user\" DROP CONSTRAINT \"ck_user_especialidad\";");

            migrationBuilder.DropColumn(
                name: "especialidad",
                table: "user");
        }
    }
}
