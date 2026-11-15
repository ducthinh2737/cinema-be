using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class AddFlexiblePricingRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CinemaId",
                table: "PricingRules",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EndDate",
                table: "PricingRules",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "EndTime",
                table: "PricingRules",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "PricingRules",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RuleType",
                table: "PricingRules",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "BASE_PRICE");

            migrationBuilder.AddColumn<DateTime>(
                name: "StartDate",
                table: "PricingRules",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "StartTime",
                table: "PricingRules",
                type: "time",
                nullable: true);

            migrationBuilder.Sql("UPDATE PricingRules SET RuleType = 'BASE_PRICE' WHERE RuleType IS NULL OR RuleType = ''");
            migrationBuilder.Sql("UPDATE PricingRules SET Name = CONCAT(N'Quy tắc #', Id) WHERE Name IS NULL OR Name = ''");

            migrationBuilder.CreateIndex(
                name: "IX_PricingRules_CinemaId",
                table: "PricingRules",
                column: "CinemaId");

            migrationBuilder.AddForeignKey(
                name: "FK_PricingRules_Cinemas_CinemaId",
                table: "PricingRules",
                column: "CinemaId",
                principalTable: "Cinemas",
                principalColumn: "CinemaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PricingRules_Cinemas_CinemaId",
                table: "PricingRules");

            migrationBuilder.DropIndex(
                name: "IX_PricingRules_CinemaId",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "CinemaId",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "EndDate",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "EndTime",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "RuleType",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "StartDate",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "StartTime",
                table: "PricingRules");
        }
    }
}
