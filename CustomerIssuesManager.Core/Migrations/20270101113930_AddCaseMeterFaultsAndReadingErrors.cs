using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCaseMeterFaultsAndReadingErrors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CaseMeterFaults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultStartDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    MeterReturnDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    BillingPeriodFrom = table.Column<DateTime>(type: "TEXT", nullable: true),
                    BillingPeriodTo = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseMeterFaults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseMeterFaults_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CaseMeterFaults_MeterFaultTypes_FaultTypeId",
                        column: x => x.FaultTypeId,
                        principalTable: "MeterFaultTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseMeterReadingErrors",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    WrongReading = table.Column<decimal>(type: "TEXT", nullable: false),
                    CorrectReading = table.Column<decimal>(type: "TEXT", nullable: false),
                    CausedBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ErrorStartDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CorrectReadingDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConsumptionDifferenceHandling = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseMeterReadingErrors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseMeterReadingErrors_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseMeterFaults_CaseId",
                table: "CaseMeterFaults",
                column: "CaseId",
                unique: true,
                filter: "\"IsDeleted\" = 0 AND \"MeterReturnDate\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CaseMeterFaults_CaseId_IsDeleted_FaultStartDate",
                table: "CaseMeterFaults",
                columns: new[] { "CaseId", "IsDeleted", "FaultStartDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseMeterFaults_FaultTypeId",
                table: "CaseMeterFaults",
                column: "FaultTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseMeterReadingErrors_CaseId",
                table: "CaseMeterReadingErrors",
                column: "CaseId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaseMeterFaults");

            migrationBuilder.DropTable(
                name: "CaseMeterReadingErrors");
        }
    }
}
