using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCaseNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CaseNumber",
                table: "Cases",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.Sql("""
                WITH numbered AS (
                    SELECT
                        "Id",
                        year_month || '-' || printf('%04d', ROW_NUMBER() OVER (
                            PARTITION BY year_month
                            ORDER BY
                                CASE
                                    WHEN "CreatedDate" IS NOT NULL
                                         AND length(trim("CreatedDate")) >= 10
                                         AND substr(trim("CreatedDate"), 5, 1) = '-'
                                         AND substr(trim("CreatedDate"), 8, 1) = '-'
                                         AND CAST(substr(trim("CreatedDate"), 1, 4) AS INTEGER) > 1900
                                         AND CAST(substr(trim("CreatedDate"), 6, 2) AS INTEGER) BETWEEN 1 AND 12
                                         AND CAST(substr(trim("CreatedDate"), 9, 2) AS INTEGER) BETWEEN 1 AND 31
                                    THEN trim("CreatedDate")
                                    ELSE '9999-12-31 23:59:59'
                                END ASC,
                                "Id" ASC
                        )) AS generated_case_number
                    FROM (
                        SELECT
                            "Id",
                            "CreatedDate",
                            CASE
                                WHEN "CreatedDate" IS NOT NULL
                                     AND length(trim("CreatedDate")) >= 10
                                     AND substr(trim("CreatedDate"), 5, 1) = '-'
                                     AND substr(trim("CreatedDate"), 8, 1) = '-'
                                     AND CAST(substr(trim("CreatedDate"), 1, 4) AS INTEGER) > 1900
                                     AND CAST(substr(trim("CreatedDate"), 6, 2) AS INTEGER) BETWEEN 1 AND 12
                                     AND CAST(substr(trim("CreatedDate"), 9, 2) AS INTEGER) BETWEEN 1 AND 31
                                THEN printf('%04d-%02d',
                                     CAST(substr(trim("CreatedDate"), 1, 4) AS INTEGER),
                                     CAST(substr(trim("CreatedDate"), 6, 2) AS INTEGER))
                                ELSE strftime('%Y-%m', 'now', 'localtime')
                            END AS year_month
                        FROM "Cases"
                        WHERE "CaseNumber" IS NULL OR trim("CaseNumber") = ''
                    )
                )
                UPDATE "Cases"
                SET "CaseNumber" = (
                    SELECT numbered.generated_case_number
                    FROM numbered
                    WHERE numbered."Id" = "Cases"."Id"
                )
                WHERE "Id" IN (SELECT "Id" FROM numbered);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Cases_CaseNumber",
                table: "Cases",
                column: "CaseNumber",
                unique: true,
                filter: "\"CaseNumber\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Cases_CaseNumber",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "CaseNumber",
                table: "Cases");
        }
    }
}
