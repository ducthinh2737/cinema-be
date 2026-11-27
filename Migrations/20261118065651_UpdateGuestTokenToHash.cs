using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class UpdateGuestTokenToHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AIChatSessions_GuestToken",
                table: "AIChatSessions");

            migrationBuilder.DropColumn(
                name: "GuestToken",
                table: "AIChatSessions");

            migrationBuilder.AddColumn<string>(
                name: "GuestTokenHash",
                table: "AIChatSessions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 56, 50, 663, DateTimeKind.Utc).AddTicks(8412));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 56, 50, 663, DateTimeKind.Utc).AddTicks(8416));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 56, 50, 663, DateTimeKind.Utc).AddTicks(8338));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 56, 50, 663, DateTimeKind.Utc).AddTicks(8343));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 56, 50, 663, DateTimeKind.Utc).AddTicks(8344));

            migrationBuilder.CreateIndex(
                name: "IX_AIChatSessions_GuestTokenHash",
                table: "AIChatSessions",
                column: "GuestTokenHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AIChatSessions_GuestTokenHash",
                table: "AIChatSessions");

            migrationBuilder.DropColumn(
                name: "GuestTokenHash",
                table: "AIChatSessions");

            migrationBuilder.AddColumn<string>(
                name: "GuestToken",
                table: "AIChatSessions",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 42, 47, 688, DateTimeKind.Utc).AddTicks(3288));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 42, 47, 688, DateTimeKind.Utc).AddTicks(3291));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 42, 47, 688, DateTimeKind.Utc).AddTicks(3198));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 42, 47, 688, DateTimeKind.Utc).AddTicks(3206));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 11, 18, 6, 42, 47, 688, DateTimeKind.Utc).AddTicks(3207));

            migrationBuilder.CreateIndex(
                name: "IX_AIChatSessions_GuestToken",
                table: "AIChatSessions",
                column: "GuestToken");
        }
    }
}
