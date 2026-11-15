using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class AddMovieScopeToPricingRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MovieId",
                table: "PricingRules",
                type: "int",
                nullable: true);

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

            migrationBuilder.CreateIndex(
                name: "IX_PricingRules_MovieId",
                table: "PricingRules",
                column: "MovieId");

            migrationBuilder.AddForeignKey(
                name: "FK_PricingRules_Movies_MovieId",
                table: "PricingRules",
                column: "MovieId",
                principalTable: "Movies",
                principalColumn: "MovieId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PricingRules_Movies_MovieId",
                table: "PricingRules");

            migrationBuilder.DropIndex(
                name: "IX_PricingRules_MovieId",
                table: "PricingRules");

            migrationBuilder.DropColumn(
                name: "MovieId",
                table: "PricingRules");

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 20, 10, 14, 20, 384, DateTimeKind.Utc).AddTicks(6219));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 20, 10, 14, 20, 384, DateTimeKind.Utc).AddTicks(6223));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 20, 10, 14, 20, 384, DateTimeKind.Utc).AddTicks(6107));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 20, 10, 14, 20, 384, DateTimeKind.Utc).AddTicks(6115));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 20, 10, 14, 20, 384, DateTimeKind.Utc).AddTicks(6116));
        }
    }
}
