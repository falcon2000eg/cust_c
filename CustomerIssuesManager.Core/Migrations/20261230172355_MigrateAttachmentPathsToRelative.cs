using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class MigrateAttachmentPathsToRelative : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Safely normalize legacy managed attachment paths under .../Attachments/Case_<id>/...
            // into portable relative paths (Case_<id>/<file>) using forward slashes.
            // Paths containing '..' or pointing to external linked files outside Attachments/Case_<id>/ are untouched.
            migrationBuilder.Sql("""
                UPDATE "Attachments"
                SET "FilePath" = SUBSTR(
                    REPLACE("FilePath", '\', '/'),
                    INSTR(LOWER(REPLACE("FilePath", '\', '/')), '/attachments/case_') + 13
                )
                WHERE "FilePath" IS NOT NULL
                  AND INSTR("FilePath", '..') = 0
                  AND INSTR(LOWER(REPLACE("FilePath", '\', '/')), '/attachments/case_') > 0
                  AND INSTR(
                        SUBSTR(
                            REPLACE("FilePath", '\', '/'),
                            INSTR(LOWER(REPLACE("FilePath", '\', '/')), '/attachments/case_') + 13
                        ),
                        '/'
                      ) > 5;
                """);

            migrationBuilder.Sql("""
                UPDATE "Attachments"
                SET "FilePath" = SUBSTR(
                    REPLACE("FilePath", '\', '/'),
                    13
                )
                WHERE "FilePath" IS NOT NULL
                  AND INSTR("FilePath", '..') = 0
                  AND LOWER(REPLACE("FilePath", '\', '/')) LIKE 'attachments/case_%/%';
                """);

            migrationBuilder.Sql("""
                UPDATE "Attachments"
                SET "FilePath" = REPLACE("FilePath", '\', '/')
                WHERE "FilePath" IS NOT NULL
                  AND INSTR("FilePath", '..') = 0
                  AND LOWER("FilePath") LIKE 'case_%\%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentional safe no-op: relative managed paths remain valid and original machine drive roots are not reconstructed.
        }
    }
}
