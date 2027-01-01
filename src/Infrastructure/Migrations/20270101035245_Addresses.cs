using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slipway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Addresses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // By hand, for IF NOT EXISTS: going back leaves the two labels, and coming forward again meets them.
            migrationBuilder.Sql("""
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'address_confirmed';
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'address_removed';
                """);

            migrationBuilder.CreateTable(
                name: "person_address",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    normalized = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_main = table.Column<bool>(type: "boolean", nullable: false),
                    link_sha256 = table.Column<string>(type: "character(64)", nullable: true),
                    link_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_address", x => x.id);
                    table.CheckConstraint("person_address_link_is_whole", "(link_sha256 IS NULL) = (link_expires_at IS NULL)");
                    table.CheckConstraint("person_address_link_sha256_hex", "link_sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("person_address_main_is_confirmed", "NOT is_main OR confirmed_at IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_person_address_identity_user_user_id",
                        column: x => x.user_id,
                        principalTable: "identity_user",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "person_address_confirmed_once",
                table: "person_address",
                column: "normalized",
                unique: true,
                filter: "confirmed_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "person_address_link",
                table: "person_address",
                column: "link_sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "person_address_listed_once",
                table: "person_address",
                columns: new[] { "user_id", "normalized" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "person_address_one_main",
                table: "person_address",
                column: "user_id",
                unique: true,
                filter: "is_main");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "person_address");

            // The two audit labels stay. PostgreSQL cannot drop one, and the log may hold entries that use them.
        }
    }
}
