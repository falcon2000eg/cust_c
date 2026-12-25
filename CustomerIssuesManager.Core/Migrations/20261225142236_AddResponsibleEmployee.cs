using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddResponsibleEmployee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ResponsibleEmployeeId",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cases_ResponsibleEmployeeId",
                table: "Cases",
                column: "ResponsibleEmployeeId");

            migrationBuilder.AddForeignKey(
                name: "FK_Cases_Employees_ResponsibleEmployeeId",
                table: "Cases",
                column: "ResponsibleEmployeeId",
                principalTable: "Employees",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Cases_Employees_ResponsibleEmployeeId",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_ResponsibleEmployeeId",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "ResponsibleEmployeeId",
                table: "Cases");
        }
    }
}
