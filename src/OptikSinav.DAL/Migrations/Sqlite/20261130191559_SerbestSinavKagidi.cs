using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OptikSinav.DAL.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class SerbestSinavKagidi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FreeformMapJson",
                table: "Exams",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SheetType",
                table: "Exams",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FreeformMapJson",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "SheetType",
                table: "Exams");
        }
    }
}
