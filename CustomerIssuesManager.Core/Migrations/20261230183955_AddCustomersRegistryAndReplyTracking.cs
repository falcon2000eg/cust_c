using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomersRegistryAndReplyTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ExpectedReplyDate",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresReply",
                table: "Correspondences",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "CustomerId",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Customers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CustomerName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SubscriberNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    NormalizedSubscriberNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedById = table.Column<int>(type: "INTEGER", nullable: true),
                    ModifiedById = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Customers_Employees_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Customers_Employees_ModifiedById",
                        column: x => x.ModifiedById,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_RequiresReply_ExpectedReplyDate",
                table: "Correspondences",
                columns: new[] { "RequiresReply", "ExpectedReplyDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Cases_CustomerId",
                table: "Cases",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_Phone",
                table: "Cases",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_ReceivedDate",
                table: "Cases",
                column: "ReceivedDate");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CreatedById",
                table: "Customers",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CustomerName",
                table: "Customers",
                column: "CustomerName");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_ModifiedById",
                table: "Customers",
                column: "ModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_NormalizedSubscriberNumber",
                table: "Customers",
                column: "NormalizedSubscriberNumber",
                unique: true,
                filter: "\"NormalizedSubscriberNumber\" IS NOT NULL AND trim(\"NormalizedSubscriberNumber\") <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_Phone",
                table: "Customers",
                column: "Phone");

            migrationBuilder.AddForeignKey(
                name: "FK_Cases_Customers_CustomerId",
                table: "Cases",
                column: "CustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // Idempotent backfill of Customers from existing non-deleted Cases with exact SQL <-> C# normalization parity
            migrationBuilder.Sql("""
                WITH normalized_cases AS (
                    SELECT
                        c."Id",
                        c."CustomerName",
                        c."SubscriberNumber",
                        c."Phone",
                        c."Address",
                        c."CreatedDate",
                        c."CreatedById",
                        trim(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                                c."SubscriberNumber",
                                '٠','0'),'١','1'),'٢','2'),'٣','3'),'٤','4'),
                                '٥','5'),'٦','6'),'٧','7'),'٨','8'),'٩','9'),
                                '۰','0'),'۱','1'),'۲','2'),'۳','3'),'۴','4'),
                                '۵','5'),'۶','6'),'۷','7'),'۸','8'),'۹','9'),
                            ' ' || char(9) || char(10) || char(13)
                        ) AS "AsciiRaw",
                        replace(replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                                c."SubscriberNumber",
                                '٠','0'),'١','1'),'٢','2'),'٣','3'),'٤','4'),
                                '٥','5'),'٦','6'),'٧','7'),'٨','8'),'٩','9'),
                                '۰','0'),'۱','1'),'۲','2'),'۳','3'),'۴','4'),
                                '۵','5'),'۶','6'),'۷','7'),'۸','8'),'۹','9'),
                            '/',''),'-',''),' ',''),char(9),''),char(10),''),char(13),'') AS "Stripped"
                    FROM "Cases" c
                    WHERE c."IsDeleted" = 0
                      AND c."SubscriberNumber" IS NOT NULL
                      AND trim(c."SubscriberNumber", ' ' || char(9) || char(10) || char(13)) <> ''
                ),
                canonicalized AS (
                    SELECT
                        "Id",
                        "CustomerName",
                        "Phone",
                        "Address",
                        "CreatedDate",
                        "CreatedById",
                        CASE
                            WHEN length("Stripped") = 14 AND "Stripped" NOT GLOB '*[^0-9]*'
                            THEN substr("Stripped",1,2)||'/'||substr("Stripped",3,2)||'/'||substr("Stripped",5,2)||'/'||substr("Stripped",7,2)||'/'||substr("Stripped",9,2)||'/'||substr("Stripped",11,2)||'/'||substr("Stripped",13,2)
                            ELSE trim("SubscriberNumber", ' ' || char(9) || char(10) || char(13))
                        END AS "DisplaySub",
                        CASE
                            WHEN length("Stripped") = 14 AND "Stripped" NOT GLOB '*[^0-9]*'
                            THEN substr("Stripped",1,2)||'/'||substr("Stripped",3,2)||'/'||substr("Stripped",5,2)||'/'||substr("Stripped",7,2)||'/'||substr("Stripped",9,2)||'/'||substr("Stripped",11,2)||'/'||substr("Stripped",13,2)
                            ELSE upper("AsciiRaw")
                        END AS "NormalizedSub"
                    FROM normalized_cases
                ),
                ranked AS (
                    SELECT
                        "Id",
                        "CustomerName",
                        "DisplaySub",
                        "NormalizedSub",
                        "Phone",
                        "Address",
                        "CreatedDate",
                        "CreatedById",
                        ROW_NUMBER() OVER (PARTITION BY "NormalizedSub" ORDER BY "Id" DESC) AS "rn"
                    FROM canonicalized
                    WHERE "NormalizedSub" <> ''
                )
                INSERT OR IGNORE INTO "Customers"
                    ("CustomerName", "SubscriberNumber", "NormalizedSubscriberNumber", "Phone", "Address", "Notes", "CreatedDate", "ModifiedDate", "CreatedById", "ModifiedById")
                SELECT
                    COALESCE(NULLIF(trim("CustomerName"), ''), 'مشترك غير مسمى'),
                    "DisplaySub",
                    "NormalizedSub",
                    NULLIF(trim("Phone"), ''),
                    NULLIF(trim("Address"), ''),
                    NULL,
                    COALESCE(NULLIF(trim("CreatedDate"), ''), CURRENT_TIMESTAMP),
                    NULL,
                    CASE WHEN EXISTS (SELECT 1 FROM "Employees" e WHERE e."Id" = ranked."CreatedById") THEN ranked."CreatedById" ELSE NULL END,
                    NULL
                FROM ranked
                WHERE "rn" = 1;

                WITH case_clean AS (
                    SELECT
                        c."Id" AS "CaseId",
                        trim(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                                c."SubscriberNumber",
                                '٠','0'),'١','1'),'٢','2'),'٣','3'),'٤','4'),
                                '٥','5'),'٦','6'),'٧','7'),'٨','8'),'٩','9'),
                                '۰','0'),'۱','1'),'۲','2'),'۳','3'),'۴','4'),
                                '۵','5'),'۶','6'),'۷','7'),'۸','8'),'۹','9'),
                            ' ' || char(9) || char(10) || char(13)
                        ) AS "AsciiRaw",
                        replace(replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                            replace(replace(replace(replace(replace(
                                c."SubscriberNumber",
                                '٠','0'),'١','1'),'٢','2'),'٣','3'),'٤','4'),
                                '٥','5'),'٦','6'),'٧','7'),'٨','8'),'٩','9'),
                                '۰','0'),'۱','1'),'۲','2'),'۳','3'),'۴','4'),
                                '۵','5'),'۶','6'),'۷','7'),'۸','8'),'۹','9'),
                            '/',''),'-',''),' ',''),char(9),''),char(10),''),char(13),'') AS "Stripped"
                    FROM "Cases" c
                    WHERE c."CustomerId" IS NULL
                      AND c."SubscriberNumber" IS NOT NULL
                      AND trim(c."SubscriberNumber", ' ' || char(9) || char(10) || char(13)) <> ''
                ),
                case_norm AS (
                    SELECT
                        "CaseId",
                        CASE
                            WHEN length("Stripped") = 14 AND "Stripped" NOT GLOB '*[^0-9]*'
                            THEN substr("Stripped",1,2)||'/'||substr("Stripped",3,2)||'/'||substr("Stripped",5,2)||'/'||substr("Stripped",7,2)||'/'||substr("Stripped",9,2)||'/'||substr("Stripped",11,2)||'/'||substr("Stripped",13,2)
                            ELSE upper("AsciiRaw")
                        END AS "NormalizedSub"
                    FROM case_clean
                )
                UPDATE "Cases"
                SET "CustomerId" = (
                    SELECT cu."Id"
                    FROM "Customers" cu
                    JOIN case_norm cn ON cn."NormalizedSub" = cu."NormalizedSubscriberNumber"
                    WHERE cn."CaseId" = "Cases"."Id"
                    LIMIT 1
                )
                WHERE "CustomerId" IS NULL
                  AND "SubscriberNumber" IS NOT NULL
                  AND trim("SubscriberNumber", ' ' || char(9) || char(10) || char(13)) <> '';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Cases_Customers_CustomerId",
                table: "Cases");

            migrationBuilder.DropTable(
                name: "Customers");

            migrationBuilder.DropIndex(
                name: "IX_Correspondences_RequiresReply_ExpectedReplyDate",
                table: "Correspondences");

            migrationBuilder.DropIndex(
                name: "IX_Cases_CustomerId",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_Phone",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_ReceivedDate",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "ExpectedReplyDate",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "RequiresReply",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "CustomerId",
                table: "Cases");
        }
    }
}
