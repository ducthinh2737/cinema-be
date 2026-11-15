using System;
using CinemaBooking.API.Models.Users;

namespace CinemaBooking.API.Models.Bookings
{
    /// <summary>
    /// Represents a temporary or active seat holding restriction imposed on a user
    /// due to multiple expired holds or abusive holding behavior.
    /// </summary>
    public class SeatHoldRestriction
    {
        public int Id { get; set; }

        public int UserId { get; set; }

        /// <summary>
        /// Type of restriction: e.g. "TemporaryHoldLimit"
        /// </summary>
        public string RestrictionType { get; set; } = "TemporaryHoldLimit";

        public string Reason { get; set; } = null!;

        public int ViolationCount { get; set; }

        public DateTime RestrictedAt { get; set; } = DateTime.UtcNow;

        public DateTime RestrictedUntil { get; set; }

        /// <summary>
        /// Status: Active, Expired, Lifted
        /// </summary>
        public string Status { get; set; } = "Active";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        // Navigation property
        public User User { get; set; } = null!;
    }
}
