using System;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Users;

namespace CinemaBooking.API.Models.Bookings
{
    /// <summary>
    /// Audit and tracking record for every seat hold attempt.
    /// Used by Anti Seat Holding Abuse engine to track frequency and detect abuse patterns.
    /// </summary>
    public class SeatHoldAttempt
    {
        public int Id { get; set; }

        public int UserId { get; set; }

        public int? BookingId { get; set; }

        public int ShowtimeId { get; set; }

        /// <summary>
        /// Comma-separated or JSON list of SeatIds held in this attempt (e.g. "101,102,103").
        /// </summary>
        public string SeatIds { get; set; } = null!;

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;

        public DateTime ExpiresAt { get; set; }

        public DateTime? ReleasedAt { get; set; }

        /// <summary>
        /// Status: Active, Completed, Expired, Cancelled, SystemFailed
        /// </summary>
        public string Status { get; set; } = "Active";

        public string? ReleaseReason { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Navigation properties
        public User User { get; set; } = null!;
        public Booking? Booking { get; set; }
        public Showtime Showtime { get; set; } = null!;
    }
}
