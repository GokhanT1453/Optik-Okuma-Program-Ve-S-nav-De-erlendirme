using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OptikSinav.DAL.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class KitapcikVeSoruIptali : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExamQuestions_ExamId_Number",
                table: "ExamQuestions");

            migrationBuilder.AddColumn<string>(
                name: "Booklet",
                table: "StudentExamPapers",
                type: "nvarchar(1)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceHash",
                table: "StudentExamPapers",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BookletCount",
                table: "Exams",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "BookletOrder",
                table: "Exams",
                type: "nvarchar(3000)",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CancelRule",
                table: "Exams",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Booklet",
                table: "ExamQuestions",
                type: "nvarchar(1)",
                nullable: false,
                defaultValue: "A");

            migrationBuilder.AddColumn<bool>(
                name: "IsCancelled",
                table: "ExamQuestions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Booklet",
                table: "AnswerKeys",
                type: "nvarchar(1)",
                nullable: false,
                defaultValue: "A");

            migrationBuilder.CreateIndex(
                name: "IX_ExamQuestions_ExamId_Booklet_Number",
                table: "ExamQuestions",
                columns: new[] { "ExamId", "Booklet", "Number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExamQuestions_ExamId_Booklet_Number",
                table: "ExamQuestions");

            migrationBuilder.DropColumn(
                name: "Booklet",
                table: "StudentExamPapers");

            migrationBuilder.DropColumn(
                name: "SourceHash",
                table: "StudentExamPapers");

            migrationBuilder.DropColumn(
                name: "BookletCount",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "BookletOrder",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "CancelRule",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "Booklet",
                table: "ExamQuestions");

            migrationBuilder.DropColumn(
                name: "IsCancelled",
                table: "ExamQuestions");

            migrationBuilder.DropColumn(
                name: "Booklet",
                table: "AnswerKeys");

            migrationBuilder.CreateIndex(
                name: "IX_ExamQuestions_ExamId_Number",
                table: "ExamQuestions",
                columns: new[] { "ExamId", "Number" },
                unique: true);
        }
    }
}
