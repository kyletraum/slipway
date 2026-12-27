using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slipway.Infrastructure.Migrations
{
    /// <summary>
    /// The label is renamed in place, so rows that hold it keep it. By hand, because the provider can
    /// add a label to an enum but not rename one.
    /// </summary>
    public partial class AmericanSpelling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("ALTER TYPE audit_event_kind RENAME VALUE 'enrolment' TO 'enrollment';");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("ALTER TYPE audit_event_kind RENAME VALUE 'enrollment' TO 'enrolment';");
    }
}
