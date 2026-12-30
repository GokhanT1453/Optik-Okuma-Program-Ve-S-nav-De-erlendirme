using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OptikSinav.DAL.Migrations.SqlServer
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
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SheetType",
                table: "Exams",
                type: "int",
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
