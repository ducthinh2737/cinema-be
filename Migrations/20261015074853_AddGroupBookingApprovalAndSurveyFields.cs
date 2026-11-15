using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupBookingApprovalAndSurveyFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('GroupSaleRequests', 'ApprovalStatus') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [ApprovalStatus] nvarchar(50) NOT NULL DEFAULT 'NotRequired';

IF COL_LENGTH('GroupSaleRequests', 'ProposedDate') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [ProposedDate] datetime2 NULL;

IF COL_LENGTH('GroupSaleRequests', 'ProposedTimeSlot') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [ProposedTimeSlot] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'ProposedHallId') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [ProposedHallId] int NULL;

IF COL_LENGTH('GroupSaleRequests', 'ProposedNotes') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [ProposedNotes] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'CancellationReason') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [CancellationReason] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RefundAmount') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RefundAmount] decimal(18,2) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RefundNotes') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RefundNotes] nvarchar(max) NULL;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Halls_ProposedHallId')
BEGIN
    ALTER TABLE [GroupSaleRequests] WITH CHECK ADD CONSTRAINT [FK_GroupSaleRequests_Halls_ProposedHallId] FOREIGN KEY([ProposedHallId])
    REFERENCES [Halls] ([HallId]);
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
