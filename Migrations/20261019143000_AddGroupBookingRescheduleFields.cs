using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CinemaBooking.API.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupBookingRescheduleFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('GroupSaleRequests', 'RescheduleStatus') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleStatus] nvarchar(50) NULL DEFAULT 'None';

IF COL_LENGTH('GroupSaleRequests', 'RescheduleRequestedAt') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleRequestedAt] datetime2 NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleDesiredDate') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleDesiredDate] datetime2 NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleDesiredTimeSlot') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleDesiredTimeSlot] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleReason') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleReason] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleTargetShowtimeId') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleTargetShowtimeId] int NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleTargetHallId') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleTargetHallId] int NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleAllocatedSeatIds') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleAllocatedSeatIds] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleAllocatedSeatNames') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleAllocatedSeatNames] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleOldPrice') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleOldPrice] decimal(18,2) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleNewPrice') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleNewPrice] decimal(18,2) NULL;

IF COL_LENGTH('GroupSaleRequests', 'ReschedulePriceDifference') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [ReschedulePriceDifference] decimal(18,2) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleReviewedByUserId') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleReviewedByUserId] int NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleReviewedAt') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleReviewedAt] datetime2 NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleStaffNotes') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleStaffNotes] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleRejectionReason') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleRejectionReason] nvarchar(max) NULL;

IF COL_LENGTH('GroupSaleRequests', 'RescheduleCompletedAt') IS NULL
    ALTER TABLE [GroupSaleRequests] ADD [RescheduleCompletedAt] datetime2 NULL;

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Showtimes_RescheduleTargetShowtimeId')
BEGIN
    ALTER TABLE [GroupSaleRequests] WITH CHECK ADD CONSTRAINT [FK_GroupSaleRequests_Showtimes_RescheduleTargetShowtimeId] FOREIGN KEY([RescheduleTargetShowtimeId])
    REFERENCES [Showtimes] ([ShowtimeId]);
END

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Halls_RescheduleTargetHallId')
BEGIN
    ALTER TABLE [GroupSaleRequests] WITH CHECK ADD CONSTRAINT [FK_GroupSaleRequests_Halls_RescheduleTargetHallId] FOREIGN KEY([RescheduleTargetHallId])
    REFERENCES [Halls] ([HallId]);
END

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_GroupSaleRequests_Users_RescheduleReviewedByUserId')
BEGIN
    ALTER TABLE [GroupSaleRequests] WITH CHECK ADD CONSTRAINT [FK_GroupSaleRequests_Users_RescheduleReviewedByUserId] FOREIGN KEY([RescheduleReviewedByUserId])
    REFERENCES [Users] ([UserId]);
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
