using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class AddInitialPriceAndSnapshotToShowtimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "InitialPrice",
                table: "Showtimes",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceSnapshot",
                table: "Showtimes",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImageUrl",
                table: "Promotions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxUsagePerUser",
                table: "Promotions",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "Promotions",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CinemaId",
                table: "PromotionConditions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HallTypeId",
                table: "PromotionConditions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SeatTypeId",
                table: "PromotionConditions",
                type: "int",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 7, 5, 59, 30, 974, DateTimeKind.Utc).AddTicks(6209));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 7, 5, 59, 30, 974, DateTimeKind.Utc).AddTicks(6216));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 7, 5, 59, 30, 974, DateTimeKind.Utc).AddTicks(6114));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 7, 5, 59, 30, 974, DateTimeKind.Utc).AddTicks(6130));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 7, 5, 59, 30, 974, DateTimeKind.Utc).AddTicks(6131));

            migrationBuilder.CreateIndex(
                name: "IX_PromotionConditions_CinemaId",
                table: "PromotionConditions",
                column: "CinemaId");

            migrationBuilder.AddForeignKey(
                name: "FK_PromotionConditions_Cinemas_CinemaId",
                table: "PromotionConditions",
                column: "CinemaId",
                principalTable: "Cinemas",
                principalColumn: "CinemaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PromotionConditions_Cinemas_CinemaId",
                table: "PromotionConditions");

            migrationBuilder.DropIndex(
                name: "IX_PromotionConditions_CinemaId",
                table: "PromotionConditions");

            migrationBuilder.DropColumn(
                name: "InitialPrice",
                table: "Showtimes");

            migrationBuilder.DropColumn(
                name: "PriceSnapshot",
                table: "Showtimes");

            migrationBuilder.DropColumn(
                name: "ImageUrl",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "MaxUsagePerUser",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "Promotions");

            migrationBuilder.DropColumn(
                name: "CinemaId",
                table: "PromotionConditions");

            migrationBuilder.DropColumn(
                name: "HallTypeId",
                table: "PromotionConditions");

            migrationBuilder.DropColumn(
                name: "SeatTypeId",
                table: "PromotionConditions");

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 21, 6, 45, 10, 134, DateTimeKind.Utc).AddTicks(7032));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 21, 6, 45, 10, 134, DateTimeKind.Utc).AddTicks(7038));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 21, 6, 45, 10, 134, DateTimeKind.Utc).AddTicks(6835));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 21, 6, 45, 10, 134, DateTimeKind.Utc).AddTicks(6844));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 21, 6, 45, 10, 134, DateTimeKind.Utc).AddTicks(6846));
        }
    }
}
