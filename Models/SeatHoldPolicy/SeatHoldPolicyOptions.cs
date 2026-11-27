using System;
using System.ComponentModel.DataAnnotations;

namespace CinemaBooking.API.Models.SeatHoldPolicy
{
    /// <summary>
    /// Configuration options for Anti Seat Holding Abuse policy.
    /// Loaded via Options pattern from "SeatHoldPolicy" in appsettings.json.
    /// </summary>
    public class SeatHoldPolicyOptions
    {
        public const string SectionName = "SeatHoldPolicy";

        /// <summary>
        /// Seat hold duration for pending bookings in minutes. Must be 10 minutes.
        /// </summary>
        [Range(1, 60, ErrorMessage = "HoldDurationMinutes must be between 1 and 60 minutes.")]
        public int HoldDurationMinutes { get; set; } = 10;

        /// <summary>
        /// Maximum allowed seats per individual booking.
        /// </summary>
        [Range(1, 50, ErrorMessage = "MaxSeatsPerBooking must be between 1 and 50.")]
        public int MaxSeatsPerBooking { get; set; } = 8;

        /// <summary>
        /// Maximum concurrent active pending holds per user account. Set to 0 for unlimited.
        /// </summary>
        [Range(0, 50, ErrorMessage = "MaxActiveHoldsPerUser must be between 0 and 50.")]
        public int MaxActiveHoldsPerUser { get; set; } = 5;

        /// <summary>
        /// Number of expired holds within tracking window before triggering restriction.
        /// </summary>
        [Range(1, 20, ErrorMessage = "MaxExpiredHolds must be at least 1.")]
        public int MaxExpiredHolds { get; set; } = 3;

        /// <summary>
        /// Sliding tracking window in minutes to evaluate expired holds.
        /// </summary>
        [Range(5, 1440, ErrorMessage = "TrackingWindowMinutes must be between 5 and 1440 minutes.")]
        public int TrackingWindowMinutes { get; set; } = 60;

        /// <summary>
        /// Temporary restriction duration in minutes when threshold is breached.
        /// </summary>
        [Range(1, 1440, ErrorMessage = "RestrictionDurationMinutes must be between 1 and 1440 minutes.")]
        public int RestrictionDurationMinutes { get; set; } = 15;

        /// <summary>
        /// Cooldown time in minutes before a user can re-hold the same seats after expiration.
        /// </summary>
        [Range(1, 120, ErrorMessage = "SameSeatCooldownMinutes must be between 1 and 120 minutes.")]
        public int SameSeatCooldownMinutes { get; set; } = 5;
    }
}
