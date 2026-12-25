using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCaseTitleAndCorrespondenceRef : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ManualReferenceNumber",
                table: "Correspondences",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "Cases",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Correspondences_ManualReferenceNumber",
                table: "Correspondences",
                column: "ManualReferenceNumber");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Correspondences_ManualReferenceNumber",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "ManualReferenceNumber",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "Cases");
        }
    }
}
