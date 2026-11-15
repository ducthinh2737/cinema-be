using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CinemaBooking.API.Models.Staff
{
    [Table("StaffShifts")]
    public class StaffShift
    {
        [Key]
        public int ShiftId { get; set; }

        public int StaffUserId { get; set; }
        public string StaffName { get; set; } = string.Empty;

        public int CinemaId { get; set; }
        public string CinemaName { get; set; } = string.Empty;

        public string CounterCode { get; set; } = "POS-01";

        public DateTime StartTime { get; set; } = DateTime.UtcNow;
        public DateTime? EndTime { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal InitialCash { get; set; } = 0;

        public int TotalTicketsSold { get; set; } = 0;
        public int TotalCombosSold { get; set; } = 0;

        [Column(TypeName = "decimal(18,2)")]
        public decimal TotalCashRevenue { get; set; } = 0;

        [Column(TypeName = "decimal(18,2)")]
        public decimal TotalCardQrRevenue { get; set; } = 0;

        [Column(TypeName = "decimal(18,2)")]
        public decimal TotalRevenue { get; set; } = 0;

        [StringLength(1000)]
        public string? Notes { get; set; }

        [StringLength(50)]
        public string Status { get; set; } = "Active"; // Active, Closed
    }
}
