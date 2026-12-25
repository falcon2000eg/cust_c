using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_YearlySequenceNumber",
                table: "Correspondences",
                column: "YearlySequenceNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_CreatedDate",
                table: "Cases",
                column: "CreatedDate");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_Priority",
                table: "Cases",
                column: "Priority");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_Status",
                table: "Cases",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_SubscriberNumber",
                table: "Cases",
                column: "SubscriberNumber");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_Timestamp",
                table: "AuditLogs",
                column: "Timestamp");

            // Ensure core foreign-key performance indexes also exist on legacy bootstrapped databases
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_Cases_CategoryId\" ON \"Cases\" (\"CategoryId\");");
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_Cases_ResponsibleEmployeeId\" ON \"Cases\" (\"ResponsibleEmployeeId\");");
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_Correspondences_CaseId\" ON \"Correspondences\" (\"CaseId\");");
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_Attachments_CaseId\" ON \"Attachments\" (\"CaseId\");");
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_AuditLogs_CaseId\" ON \"AuditLogs\" (\"CaseId\");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Correspondences_YearlySequenceNumber",
                table: "Correspondences");

            migrationBuilder.DropIndex(
                name: "IX_Cases_CreatedDate",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_Priority",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_Status",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_SubscriberNumber",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_Timestamp",
                table: "AuditLogs");
        }
    }
}
