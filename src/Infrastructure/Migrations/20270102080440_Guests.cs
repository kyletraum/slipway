using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slipway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Guests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // By hand, for IF NOT EXISTS: going back leaves the label, and coming forward again meets it.
            migrationBuilder.Sql("ALTER TYPE user_role ADD VALUE IF NOT EXISTS 'guest';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The version before knows no such role, and could not read them. Only a demo has any.
            migrationBuilder.Sql("DELETE FROM identity_user WHERE role = 'guest';");
        }
    }
}
