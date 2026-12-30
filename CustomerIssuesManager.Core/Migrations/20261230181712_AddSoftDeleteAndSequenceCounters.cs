using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddSoftDeleteAndSequenceCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Correspondences_YearlySequenceNumber",
                table: "Correspondences");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeletedById",
                table: "Correspondences",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "Correspondences",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Cases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeletedById",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "Cases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SequenceCounters",
                columns: table => new
                {
                    SequenceKey = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    LastValue = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SequenceCounters", x => x.SequenceKey);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_DeletedById",
                table: "Correspondences",
                column: "DeletedById");

            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_IsDeleted",
                table: "Correspondences",
                column: "IsDeleted");

            migrationBuilder.Sql("""
                WITH duplicates AS (
                    SELECT
                        "Id",
                        "YearlySequenceNumber",
                        ROW_NUMBER() OVER (PARTITION BY "YearlySequenceNumber" ORDER BY "Id" ASC) AS rn
                    FROM "Correspondences"
                    WHERE "YearlySequenceNumber" IS NOT NULL
                      AND trim("YearlySequenceNumber") <> ''
                )
                UPDATE "Correspondences"
                SET "YearlySequenceNumber" = "YearlySequenceNumber" || '-DUP-' || CAST("Id" AS TEXT)
                WHERE "Id" IN (SELECT "Id" FROM duplicates WHERE rn > 1);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_YearlySequenceNumber",
                table: "Correspondences",
                column: "YearlySequenceNumber",
                unique: true,
                filter: "\"YearlySequenceNumber\" IS NOT NULL AND trim(\"YearlySequenceNumber\") <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_DeletedById",
                table: "Cases",
                column: "DeletedById");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_IsDeleted",
                table: "Cases",
                column: "IsDeleted");

            migrationBuilder.AddForeignKey(
                name: "FK_Cases_Employees_DeletedById",
                table: "Cases",
                column: "DeletedById",
                principalTable: "Employees",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Correspondences_Employees_DeletedById",
                table: "Correspondences",
                column: "DeletedById",
                principalTable: "Employees",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.Sql("""
                INSERT OR IGNORE INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                SELECT
                    'CASE:' || substr(trim("CaseNumber"), 1, 7),
                    CAST(substr(trim("CaseNumber"), 1, 4) AS INTEGER),
                    MAX(CAST(substr(trim("CaseNumber"), 9) AS INTEGER)),
                    strftime('%Y-%m-%d %H:%M:%S', 'now', 'localtime')
                FROM "Cases"
                WHERE "CaseNumber" IS NOT NULL
                  AND length(trim("CaseNumber")) >= 9
                  AND substr(trim("CaseNumber"), 1, 4) NOT GLOB '*[^0-9]*'
                  AND substr(trim("CaseNumber"), 5, 1) = '-'
                  AND substr(trim("CaseNumber"), 6, 2) NOT GLOB '*[^0-9]*'
                  AND substr(trim("CaseNumber"), 8, 1) = '-'
                  AND CAST(substr(trim("CaseNumber"), 1, 4) AS INTEGER) > 1900
                  AND CAST(substr(trim("CaseNumber"), 6, 2) AS INTEGER) BETWEEN 1 AND 12
                  AND CAST(substr(trim("CaseNumber"), 9) AS INTEGER) > 0
                GROUP BY substr(trim("CaseNumber"), 1, 7);

                INSERT OR IGNORE INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                SELECT
                    'CORR:' || substr(trim("YearlySequenceNumber"), 1, 4),
                    CAST(substr(trim("YearlySequenceNumber"), 1, 4) AS INTEGER),
                    MAX(CAST(substr(trim("YearlySequenceNumber"), 6) AS INTEGER)),
                    strftime('%Y-%m-%d %H:%M:%S', 'now', 'localtime')
                FROM "Correspondences"
                WHERE "YearlySequenceNumber" IS NOT NULL
                  AND length(trim("YearlySequenceNumber")) >= 6
                  AND substr(trim("YearlySequenceNumber"), 1, 4) NOT GLOB '*[^0-9]*'
                  AND substr(trim("YearlySequenceNumber"), 5, 1) = '-'
                  AND CAST(substr(trim("YearlySequenceNumber"), 1, 4) AS INTEGER) > 1900
                  AND CAST(substr(trim("YearlySequenceNumber"), 6) AS INTEGER) > 0
                GROUP BY substr(trim("YearlySequenceNumber"), 1, 4);

                INSERT OR IGNORE INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                SELECT
                    'CASE_CORR:' || CAST("CaseId" AS TEXT),
                    0,
                    MAX("CaseSequenceNumber"),
                    strftime('%Y-%m-%d %H:%M:%S', 'now', 'localtime')
                FROM "Correspondences"
                WHERE "CaseSequenceNumber" > 0
                GROUP BY "CaseId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Cases_Employees_DeletedById",
                table: "Cases");

            migrationBuilder.DropForeignKey(
                name: "FK_Correspondences_Employees_DeletedById",
                table: "Correspondences");

            migrationBuilder.DropTable(
                name: "SequenceCounters");

            migrationBuilder.DropIndex(
                name: "IX_Correspondences_DeletedById",
                table: "Correspondences");

            migrationBuilder.DropIndex(
                name: "IX_Correspondences_IsDeleted",
                table: "Correspondences");

            migrationBuilder.DropIndex(
                name: "IX_Correspondences_YearlySequenceNumber",
                table: "Correspondences");

            migrationBuilder.DropIndex(
                name: "IX_Cases_DeletedById",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_IsDeleted",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "DeletedById",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "DeletedById",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "Cases");

            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_YearlySequenceNumber",
                table: "Correspondences",
                column: "YearlySequenceNumber");
        }
    }
}
