using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddNormalizedSearchColumnsAndIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NormalizedSearchText",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedSearchText",
                table: "Cases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedSubscriberDigits",
                table: "Cases",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedSearchText",
                table: "Attachments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cases_IsDeleted_Status_CreatedDate",
                table: "Cases",
                columns: new[] { "IsDeleted", "Status", "CreatedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Cases_NormalizedSubscriberDigits",
                table: "Cases",
                column: "NormalizedSubscriberDigits");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Cases_IsDeleted_Status_CreatedDate",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_NormalizedSubscriberDigits",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "NormalizedSearchText",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "NormalizedSearchText",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "NormalizedSubscriberDigits",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "NormalizedSearchText",
                table: "Attachments");
        }
    }
}
