using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slipway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Roles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:Enum:audit_event_kind", "enrollment,sign_in_succeeded,sign_in_failed,sign_out,sessions_revoked,owner_reset")
                .Annotation("Npgsql:Enum:user_role", "visitor,member,admin")
                .OldAnnotation("Npgsql:Enum:audit_event_kind", "enrollment,sign_in_succeeded,sign_in_failed,sign_out,sessions_revoked,owner_reset");

            // Whoever is here already enrolled with the setup code. By hand, because the generated column
            // gave them no valid role. The default is for those rows only: afterward a user made
            // without a role is refused.
            migrationBuilder.Sql("""
                ALTER TABLE identity_user ADD COLUMN role user_role NOT NULL DEFAULT 'admin';
                ALTER TABLE identity_user ALTER COLUMN role DROP DEFAULT;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "role",
                table: "identity_user");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:Enum:audit_event_kind", "enrollment,sign_in_succeeded,sign_in_failed,sign_out,sessions_revoked,owner_reset")
                .OldAnnotation("Npgsql:Enum:audit_event_kind", "enrollment,sign_in_succeeded,sign_in_failed,sign_out,sessions_revoked,owner_reset")
                .OldAnnotation("Npgsql:Enum:user_role", "visitor,member,admin");
        }
    }
}
