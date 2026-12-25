using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCorrespondenceReplyFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DateReceived",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Receiver",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponseContent",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResponseDate",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                table: "Correspondences",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DateReceived",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "Receiver",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "ResponseContent",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "ResponseDate",
                table: "Correspondences");

            migrationBuilder.DropColumn(
                name: "Subject",
                table: "Correspondences");
        }
    }
}
