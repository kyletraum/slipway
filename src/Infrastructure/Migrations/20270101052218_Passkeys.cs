using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slipway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Passkeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // By hand, for IF NOT EXISTS: going back leaves the labels, and coming forward again meets them.
            migrationBuilder.Sql("""
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'passkey_added';
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'passkey_removed';
                ALTER TYPE audit_event_kind ADD VALUE IF NOT EXISTS 'way_back_used';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The labels stay. PostgreSQL cannot drop one, and the log may hold entries that use them.
        }
    }
}
