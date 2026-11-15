using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupBookingComprehensiveSystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ImageUrl",
                table: "Combos",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.Sql(@"
IF OBJECT_ID(N'[GroupSaleRequests]', N'U') IS NULL
BEGIN
    CREATE TABLE [GroupSaleRequests] (
        [Id] int NOT NULL IDENTITY(1, 1),
        [RequestCode] nvarchar(50) NOT NULL,
        [UserId] int NULL,
        [FullName] nvarchar(150) NOT NULL,
        [PhoneNumber] nvarchar(30) NOT NULL,
        [Email] nvarchar(150) NULL,
        [CompanyName] nvarchar(250) NULL,
        [EstimatedTickets] int NOT NULL,
        [ShowtimeId] int NULL,
        [CinemaId] int NULL,
        [MovieTitle] nvarchar(250) NULL,
        [DesiredDate] datetime2 NULL,
        [DesiredTimeSlot] nvarchar(max) NULL,
        [IsPrivateScreening] bit NOT NULL DEFAULT 0,
        [HasFandB] bit NOT NULL DEFAULT 0,
        [RequiresInvoice] bit NOT NULL DEFAULT 0,
        [TaxNumber] nvarchar(max) NULL,
        [CompanyAddress] nvarchar(max) NULL,
        [InvoiceRecipientEmail] nvarchar(max) NULL,
        [AssignedHallId] int NULL,
        [AssignedHallIds] nvarchar(max) NULL,
        [Notes] nvarchar(max) NULL,
        [Status] nvarchar(50) NOT NULL,
        [PaymentStatus] nvarchar(50) NOT NULL,
        [TicketStatus] nvarchar(50) NOT NULL,
        [TicketUnitPrice] decimal(18,2) NULL,
        [TicketQuantity] int NULL,
        [TicketSubtotal] decimal(18,2) NULL,
        [ComboSubtotal] decimal(18,2) NULL,
        [ExtraServicesFee] decimal(18,2) NULL,
        [DiscountRate] decimal(18,2) NULL,
        [DiscountAmount] decimal(18,2) NULL,
        [QuotedPrice] decimal(18,2) NULL,
        [TotalAmount] decimal(18,2) NULL,
        [DepositAmount] decimal(18,2) NULL,
        [PaidAmount] decimal(18,2) NOT NULL DEFAULT 0,
        [RemainingAmount] decimal(18,2) NULL,
        [QuotationExpiresAt] datetime2 NULL,
        [QuotationTerms] nvarchar(max) NULL,
        [RequiresManagerApproval] bit NOT NULL DEFAULT 0,
        [ApprovedByUserId] int NULL,
        [ApprovedAt] datetime2 NULL,
        [CustomerConfirmedAt] datetime2 NULL,
        [CustomerRejectionReason] nvarchar(max) NULL,
        [AllocatedSeatIds] nvarchar(max) NULL,
        [AllocatedSeatNames] nvarchar(max) NULL,
        [ConfirmedBookingId] int NULL,
        [StaffNotes] nvarchar(max) NULL,
        [AssignedStaffId] int NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        CONSTRAINT [PK_GroupSaleRequests] PRIMARY KEY ([Id])
    );
END
ELSE
BEGIN
    IF COL_LENGTH('GroupSaleRequests', 'RequestCode') IS NULL ALTER TABLE [GroupSaleRequests] ADD [RequestCode] nvarchar(50) NOT NULL DEFAULT '';
    IF COL_LENGTH('GroupSaleRequests', 'UserId') IS NULL ALTER TABLE [GroupSaleRequests] ADD [UserId] int NULL;
    IF COL_LENGTH('GroupSaleRequests', 'IsPrivateScreening') IS NULL ALTER TABLE [GroupSaleRequests] ADD [IsPrivateScreening] bit NOT NULL DEFAULT 0;
    IF COL_LENGTH('GroupSaleRequests', 'HasFandB') IS NULL ALTER TABLE [GroupSaleRequests] ADD [HasFandB] bit NOT NULL DEFAULT 0;
    IF COL_LENGTH('GroupSaleRequests', 'RequiresInvoice') IS NULL ALTER TABLE [GroupSaleRequests] ADD [RequiresInvoice] bit NOT NULL DEFAULT 0;
    IF COL_LENGTH('GroupSaleRequests', 'TaxNumber') IS NULL ALTER TABLE [GroupSaleRequests] ADD [TaxNumber] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'CompanyAddress') IS NULL ALTER TABLE [GroupSaleRequests] ADD [CompanyAddress] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'InvoiceRecipientEmail') IS NULL ALTER TABLE [GroupSaleRequests] ADD [InvoiceRecipientEmail] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'PaymentStatus') IS NULL ALTER TABLE [GroupSaleRequests] ADD [PaymentStatus] nvarchar(50) NOT NULL DEFAULT 'Unpaid';
    IF COL_LENGTH('GroupSaleRequests', 'TicketStatus') IS NULL ALTER TABLE [GroupSaleRequests] ADD [TicketStatus] nvarchar(50) NOT NULL DEFAULT 'Unissued';
    IF COL_LENGTH('GroupSaleRequests', 'TicketUnitPrice') IS NULL ALTER TABLE [GroupSaleRequests] ADD [TicketUnitPrice] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'TicketQuantity') IS NULL ALTER TABLE [GroupSaleRequests] ADD [TicketQuantity] int NULL;
    IF COL_LENGTH('GroupSaleRequests', 'TicketSubtotal') IS NULL ALTER TABLE [GroupSaleRequests] ADD [TicketSubtotal] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'ComboSubtotal') IS NULL ALTER TABLE [GroupSaleRequests] ADD [ComboSubtotal] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'ExtraServicesFee') IS NULL ALTER TABLE [GroupSaleRequests] ADD [ExtraServicesFee] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'DiscountRate') IS NULL ALTER TABLE [GroupSaleRequests] ADD [DiscountRate] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'DiscountAmount') IS NULL ALTER TABLE [GroupSaleRequests] ADD [DiscountAmount] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'TotalAmount') IS NULL ALTER TABLE [GroupSaleRequests] ADD [TotalAmount] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'PaidAmount') IS NULL ALTER TABLE [GroupSaleRequests] ADD [PaidAmount] decimal(18,2) NOT NULL DEFAULT 0;
    IF COL_LENGTH('GroupSaleRequests', 'RemainingAmount') IS NULL ALTER TABLE [GroupSaleRequests] ADD [RemainingAmount] decimal(18,2) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'QuotationExpiresAt') IS NULL ALTER TABLE [GroupSaleRequests] ADD [QuotationExpiresAt] datetime2 NULL;
    IF COL_LENGTH('GroupSaleRequests', 'QuotationTerms') IS NULL ALTER TABLE [GroupSaleRequests] ADD [QuotationTerms] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'RequiresManagerApproval') IS NULL ALTER TABLE [GroupSaleRequests] ADD [RequiresManagerApproval] bit NOT NULL DEFAULT 0;
    IF COL_LENGTH('GroupSaleRequests', 'ApprovedByUserId') IS NULL ALTER TABLE [GroupSaleRequests] ADD [ApprovedByUserId] int NULL;
    IF COL_LENGTH('GroupSaleRequests', 'ApprovedAt') IS NULL ALTER TABLE [GroupSaleRequests] ADD [ApprovedAt] datetime2 NULL;
    IF COL_LENGTH('GroupSaleRequests', 'CustomerConfirmedAt') IS NULL ALTER TABLE [GroupSaleRequests] ADD [CustomerConfirmedAt] datetime2 NULL;
    IF COL_LENGTH('GroupSaleRequests', 'CustomerRejectionReason') IS NULL ALTER TABLE [GroupSaleRequests] ADD [CustomerRejectionReason] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'AllocatedSeatIds') IS NULL ALTER TABLE [GroupSaleRequests] ADD [AllocatedSeatIds] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'AllocatedSeatNames') IS NULL ALTER TABLE [GroupSaleRequests] ADD [AllocatedSeatNames] nvarchar(max) NULL;
    IF COL_LENGTH('GroupSaleRequests', 'ConfirmedBookingId') IS NULL ALTER TABLE [GroupSaleRequests] ADD [ConfirmedBookingId] int NULL;
END

EXEC(N'UPDATE [GroupSaleRequests] SET [RequestCode] = CONCAT(''GB-20261013-'', RIGHT(''0000'' + CAST([Id] AS VARCHAR(4)), 4)) WHERE [RequestCode] = '''' OR [RequestCode] IS NULL;');

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Cinemas_CinemaId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Cinemas_CinemaId] FOREIGN KEY ([CinemaId]) REFERENCES [Cinemas] ([CinemaId]) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Halls_AssignedHallId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Halls_AssignedHallId] FOREIGN KEY ([AssignedHallId]) REFERENCES [Halls] ([HallId]) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Showtimes_ShowtimeId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Showtimes_ShowtimeId] FOREIGN KEY ([ShowtimeId]) REFERENCES [Showtimes] ([ShowtimeId]) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Users_AssignedStaffId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Users_AssignedStaffId] FOREIGN KEY ([AssignedStaffId]) REFERENCES [Users] ([UserId]) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Users_ApprovedByUserId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Users_ApprovedByUserId] FOREIGN KEY ([ApprovedByUserId]) REFERENCES [Users] ([UserId]) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Users_UserId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([UserId]) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Bookings_ConfirmedBookingId')
    ALTER TABLE [GroupSaleRequests] ADD CONSTRAINT [FK_GroupSaleRequests_Bookings_ConfirmedBookingId] FOREIGN KEY ([ConfirmedBookingId]) REFERENCES [Bookings] ([BookingId]) ON DELETE NO ACTION;
");

            migrationBuilder.CreateTable(
                name: "GroupBookingItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GroupSaleRequestId = table.Column<int>(type: "int", nullable: false),
                    ComboId = table.Column<int>(type: "int", nullable: true),
                    ItemName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    TotalPrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupBookingItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupBookingItems_Combos_ComboId",
                        column: x => x.ComboId,
                        principalTable: "Combos",
                        principalColumn: "ComboId",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_GroupBookingItems_GroupSaleRequests_GroupSaleRequestId",
                        column: x => x.GroupSaleRequestId,
                        principalTable: "GroupSaleRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GroupBookingLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GroupSaleRequestId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: true),
                    Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PreviousStatus = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    NewStatus = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupBookingLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupBookingLogs_GroupSaleRequests_GroupSaleRequestId",
                        column: x => x.GroupSaleRequestId,
                        principalTable: "GroupSaleRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GroupBookingLogs_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "GroupBookingPayments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GroupSaleRequestId = table.Column<int>(type: "int", nullable: false),
                    PaymentCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PaymentType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    PaymentMethod = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    QrImageUrl = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TransferContent = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TransactionReference = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ConfirmedByUserId = table.Column<int>(type: "int", nullable: true),
                    ConfirmedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupBookingPayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupBookingPayments_GroupSaleRequests_GroupSaleRequestId",
                        column: x => x.GroupSaleRequestId,
                        principalTable: "GroupSaleRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GroupBookingPayments_Users_ConfirmedByUserId",
                        column: x => x.ConfirmedByUserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 13, 9, 25, 34, 824, DateTimeKind.Utc).AddTicks(8388));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 13, 9, 25, 34, 824, DateTimeKind.Utc).AddTicks(8391));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 13, 9, 25, 34, 824, DateTimeKind.Utc).AddTicks(8331));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 13, 9, 25, 34, 824, DateTimeKind.Utc).AddTicks(8336));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 10, 13, 9, 25, 34, 824, DateTimeKind.Utc).AddTicks(8337));

            migrationBuilder.CreateIndex(
                name: "IX_GroupBookingItems_ComboId",
                table: "GroupBookingItems",
                column: "ComboId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupBookingItems_GroupSaleRequestId",
                table: "GroupBookingItems",
                column: "GroupSaleRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupBookingLogs_GroupSaleRequestId",
                table: "GroupBookingLogs",
                column: "GroupSaleRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupBookingLogs_UserId",
                table: "GroupBookingLogs",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupBookingPayments_ConfirmedByUserId",
                table: "GroupBookingPayments",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupBookingPayments_GroupSaleRequestId",
                table: "GroupBookingPayments",
                column: "GroupSaleRequestId");

            migrationBuilder.Sql(@"
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_ApprovedByUserId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_ApprovedByUserId] ON [GroupSaleRequests] ([ApprovedByUserId]);

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_AssignedHallId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_AssignedHallId] ON [GroupSaleRequests] ([AssignedHallId]);

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_AssignedStaffId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_AssignedStaffId] ON [GroupSaleRequests] ([AssignedStaffId]);

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_CinemaId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_CinemaId] ON [GroupSaleRequests] ([CinemaId]);

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_ConfirmedBookingId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_ConfirmedBookingId] ON [GroupSaleRequests] ([ConfirmedBookingId]);

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_ShowtimeId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_ShowtimeId] ON [GroupSaleRequests] ([ShowtimeId]);

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_GroupSaleRequests_UserId' AND object_id = OBJECT_ID('GroupSaleRequests'))
    CREATE INDEX [IX_GroupSaleRequests_UserId] ON [GroupSaleRequests] ([UserId]);
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GroupBookingItems");

            migrationBuilder.DropTable(
                name: "GroupBookingLogs");

            migrationBuilder.DropTable(
                name: "GroupBookingPayments");

            migrationBuilder.DropTable(
                name: "GroupSaleRequests");

            migrationBuilder.AlterColumn<string>(
                name: "ImageUrl",
                table: "Combos",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 7, 1, 5, 31, 36, 956, DateTimeKind.Utc).AddTicks(5745));

            migrationBuilder.UpdateData(
                table: "Cinemas",
                keyColumn: "CinemaId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 7, 1, 5, 31, 36, 956, DateTimeKind.Utc).AddTicks(5748));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 1,
                column: "CreatedAt",
                value: new DateTime(2026, 7, 1, 5, 31, 36, 956, DateTimeKind.Utc).AddTicks(5690));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 2,
                column: "CreatedAt",
                value: new DateTime(2026, 7, 1, 5, 31, 36, 956, DateTimeKind.Utc).AddTicks(5694));

            migrationBuilder.UpdateData(
                table: "Genres",
                keyColumn: "GenreId",
                keyValue: 3,
                column: "CreatedAt",
                value: new DateTime(2026, 7, 1, 5, 31, 36, 956, DateTimeKind.Utc).AddTicks(5695));
        }
    }
}
