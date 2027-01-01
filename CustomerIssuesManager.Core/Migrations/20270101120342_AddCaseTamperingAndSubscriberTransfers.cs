using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCaseTamperingAndSubscriberTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CaseMeterTamperings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    TamperingTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    DetectedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Details = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseMeterTamperings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseMeterTamperings_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CaseMeterTamperings_TamperingTypes_TamperingTypeId",
                        column: x => x.TamperingTypeId,
                        principalTable: "TamperingTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseSubscriberTransfers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    SubscriberNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    NormalizedSubscriberDigits = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PreviousCustomerName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    PreviousContractDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NewCustomerName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    NewContractDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    TransferDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActualGasConsumptionStartDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseSubscriberTransfers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseSubscriberTransfers_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseMeterTamperings_CaseId",
                table: "CaseMeterTamperings",
                column: "CaseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseMeterTamperings_TamperingTypeId",
                table: "CaseMeterTamperings",
                column: "TamperingTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseSubscriberTransfers_CaseId",
                table: "CaseSubscriberTransfers",
                column: "CaseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseSubscriberTransfers_NormalizedSubscriberDigits_TransferDate_Id",
                table: "CaseSubscriberTransfers",
                columns: new[] { "NormalizedSubscriberDigits", "TransferDate", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaseMeterTamperings");

            migrationBuilder.DropTable(
                name: "CaseSubscriberTransfers");
        }
    }
}
