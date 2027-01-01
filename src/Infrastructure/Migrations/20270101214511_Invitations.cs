using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slipway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Invitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // By hand, for IF NOT EXISTS: going back leaves the labels, and coming forward again meets them.
            migrationBuilder.Sql("""
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'invitation_sent';
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'joined';
                """);

            migrationBuilder.CreateTable(
                name: "invitation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    normalized = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    invited_by_id = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    link_sha256 = table.Column<string>(type: "character(64)", nullable: false),
                    link_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invitation", x => x.id);
                    table.CheckConstraint("invitation_link_sha256_hex", "link_sha256 ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_invitation_identity_user_invited_by_id",
                        column: x => x.invited_by_id,
                        principalTable: "identity_user",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "invitation_link",
                table: "invitation",
                column: "link_sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "invitation_one_for_an_address",
                table: "invitation",
                column: "normalized",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invitation_invited_by_id",
                table: "invitation",
                column: "invited_by_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "invitation");

            // The labels stay. PostgreSQL cannot drop one, and the log may hold entries that use them.
        }
    }
}
