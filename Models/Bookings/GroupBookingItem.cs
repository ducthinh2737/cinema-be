using System;
using CinemaBooking.API.Models.Combos;

namespace CinemaBooking.API.Models.Bookings
{
    public class GroupBookingItem
    {
        public int Id { get; set; }

        public int GroupSaleRequestId { get; set; }
        public GroupSaleRequest? GroupSaleRequest { get; set; }

        public int? ComboId { get; set; }
        public Combo? Combo { get; set; }

        public string ItemName { get; set; } = string.Empty;

        public int Quantity { get; set; } = 1;

        public decimal UnitPrice { get; set; }

        public decimal TotalPrice { get; set; }

        public string? Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
