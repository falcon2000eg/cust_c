using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCorrespondenceAttachmentLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CorrespondenceId",
                table: "Attachments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Attachments_CorrespondenceId",
                table: "Attachments",
                column: "CorrespondenceId");

            migrationBuilder.AddForeignKey(
                name: "FK_Attachments_Correspondences_CorrespondenceId",
                table: "Attachments",
                column: "CorrespondenceId",
                principalTable: "Correspondences",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Attachments_Correspondences_CorrespondenceId",
                table: "Attachments");

            migrationBuilder.DropIndex(
                name: "IX_Attachments_CorrespondenceId",
                table: "Attachments");

            migrationBuilder.DropColumn(
                name: "CorrespondenceId",
                table: "Attachments");
        }
    }
}
