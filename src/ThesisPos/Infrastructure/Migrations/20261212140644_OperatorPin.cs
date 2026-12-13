using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ThesisPos.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OperatorPin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PinHash",
                table: "Operators",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PinHash",
                table: "Operators");
        }
    }
}
