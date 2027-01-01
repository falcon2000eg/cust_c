using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerIssuesManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV2LookupsAndCaseSubscriberMeterFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BusinessActivityId",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MeterCodeId",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MeterNumber",
                table: "Cases",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SubscriberType",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BusinessActivities",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessActivities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MeterCodes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MeterCodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MeterFaultTypes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MeterFaultTypes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TamperingTypes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TamperingTypes", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cases_BusinessActivityId",
                table: "Cases",
                column: "BusinessActivityId");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_MeterCodeId",
                table: "Cases",
                column: "MeterCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_MeterNumber",
                table: "Cases",
                column: "MeterNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_SubscriberType",
                table: "Cases",
                column: "SubscriberType");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessActivities_IsActive",
                table: "BusinessActivities",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessActivities_Name",
                table: "BusinessActivities",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MeterCodes_IsActive",
                table: "MeterCodes",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_MeterCodes_Name",
                table: "MeterCodes",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MeterFaultTypes_IsActive",
                table: "MeterFaultTypes",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_MeterFaultTypes_Name",
                table: "MeterFaultTypes",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TamperingTypes_IsActive",
                table: "TamperingTypes",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_TamperingTypes_Name",
                table: "TamperingTypes",
                column: "Name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Cases_BusinessActivities_BusinessActivityId",
                table: "Cases",
                column: "BusinessActivityId",
                principalTable: "BusinessActivities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Cases_MeterCodes_MeterCodeId",
                table: "Cases",
                column: "MeterCodeId",
                principalTable: "MeterCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Cases_BusinessActivities_BusinessActivityId",
                table: "Cases");

            migrationBuilder.DropForeignKey(
                name: "FK_Cases_MeterCodes_MeterCodeId",
                table: "Cases");

            migrationBuilder.DropTable(
                name: "BusinessActivities");

            migrationBuilder.DropTable(
                name: "MeterCodes");

            migrationBuilder.DropTable(
                name: "MeterFaultTypes");

            migrationBuilder.DropTable(
                name: "TamperingTypes");

            migrationBuilder.DropIndex(
                name: "IX_Cases_BusinessActivityId",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_MeterCodeId",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_MeterNumber",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_Cases_SubscriberType",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "BusinessActivityId",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "MeterCodeId",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "MeterNumber",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "SubscriberType",
                table: "Cases");
        }
    }
}
