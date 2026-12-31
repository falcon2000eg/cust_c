using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCaseActionsAndCategorySla : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SlaTargetDays",
                table: "IssueCategories",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CaseActions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    ActionDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActionType = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: "متابعة"),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    PerformedByEmployeeId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseActions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseActions_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CaseActions_Employees_PerformedByEmployeeId",
                        column: x => x.PerformedByEmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 1,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 2,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 3,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 4,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 5,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 6,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 7,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 8,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 9,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 10,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.UpdateData(
                table: "IssueCategories",
                keyColumn: "Id",
                keyValue: 11,
                column: "SlaTargetDays",
                value: null);

            migrationBuilder.CreateIndex(
                name: "IX_CaseActions_CaseId_IsDeleted_ActionDate",
                table: "CaseActions",
                columns: new[] { "CaseId", "IsDeleted", "ActionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseActions_PerformedByEmployeeId",
                table: "CaseActions",
                column: "PerformedByEmployeeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaseActions");

            migrationBuilder.DropColumn(
                name: "SlaTargetDays",
                table: "IssueCategories");
        }
    }
}
