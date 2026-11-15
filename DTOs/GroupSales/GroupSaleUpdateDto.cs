using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace CinemaBooking.API.DTOs.GroupSales
{
    public class GroupSaleUpdateDto
    {
        [Required(ErrorMessage = "Trạng thái là bắt buộc.")]
        public string Status { get; set; } = "Pending";

        public decimal? QuotedPrice { get; set; }

        public decimal? DepositAmount { get; set; }

        public string? StaffNotes { get; set; }

        public int? AssignedStaffId { get; set; }

        public int? AssignedHallId { get; set; }

        public List<int>? AssignedHallIds { get; set; }

        public int? ShowtimeId { get; set; }
    }

    public class QuickStatusUpdateDto
    {
        [Required(ErrorMessage = "Trạng thái là bắt buộc.")]
        public string Status { get; set; } = "Pending";
    }
}
