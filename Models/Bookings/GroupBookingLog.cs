using System;
using CinemaBooking.API.Models.Users;

namespace CinemaBooking.API.Models.Bookings
{
    public class GroupBookingLog
    {
        public int Id { get; set; }

        public int GroupSaleRequestId { get; set; }
        public GroupSaleRequest? GroupSaleRequest { get; set; }

        public int? UserId { get; set; }
        public User? User { get; set; }

        public string Action { get; set; } = string.Empty;

        public string? PreviousStatus { get; set; }

        public string? NewStatus { get; set; }

        public string? Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
