using System;
using System.Collections.Generic;

namespace CinemaBooking.API.DTOs.Staff
{
    public class StaffShiftStartDto
    {
        public int CinemaId { get; set; }
        public string CounterCode { get; set; } = "POS-01";
        public decimal InitialCash { get; set; } = 0;
    }

    public class StaffShiftEndDto
    {
        public decimal? ActualCash { get; set; }
        public string? Notes { get; set; }
    }

    public class StaffShiftResponseDto
    {
        public int ShiftId { get; set; }
        public int StaffUserId { get; set; }
        public string StaffName { get; set; } = string.Empty;
        public int CinemaId { get; set; }
        public string CinemaName { get; set; } = string.Empty;
        public string CounterCode { get; set; } = "POS-01";
        public DateTime StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public decimal InitialCash { get; set; }
        public int TotalTicketsSold { get; set; }
        public int TotalCombosSold { get; set; }
        public decimal TotalCashRevenue { get; set; }
        public decimal TotalCardQrRevenue { get; set; }
        public decimal TotalRevenue { get; set; }
        public decimal ExpectedCashInDrawer => InitialCash + TotalCashRevenue;
        public string? Notes { get; set; }
        public string Status { get; set; } = "Active";
    }

    public class StaffPosComboItemDto
    {
        public int ComboId { get; set; }
        public int Quantity { get; set; }
    }

    public class StaffPosOrderDto
    {
        public int ShowtimeId { get; set; }
        public List<int> SeatIds { get; set; } = new();
        public string DiscountType { get; set; } = "Standard"; // Standard, Student, Senior
        public List<StaffPosComboItemDto> Combos { get; set; } = new();
        public string? CustomerName { get; set; }
        public string? CustomerPhone { get; set; }
        public string PaymentMethod { get; set; } = "Cash"; // Cash, VietQR, POS_Card
        public decimal? CashGiven { get; set; }
    }

    public class StaffChangeSeatDto
    {
        public int BookingId { get; set; }
        public int OldSeatId { get; set; }
        public int NewSeatId { get; set; }
        public string Reason { get; set; } = "Sự cố ghế hỏng phòng chiếu";
    }

    public class StaffReprintTicketDto
    {
        public string? Reason { get; set; } = "Vé bị mờ / hỏng / khách làm mất";
    }

    public class PrintableComboItemDto
    {
        public string ComboName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public decimal Price { get; set; }
        public decimal TotalPrice => Quantity * Price;
    }

    public class StaffTicketPrintPayloadDto
    {
        public int BookingId { get; set; }
        public string BookingCode { get; set; } = string.Empty;
        public string CinemaName { get; set; } = string.Empty;
        public string? CinemaAddress { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public string? AgeRating { get; set; }
        public string HallName { get; set; } = string.Empty;
        public DateTime ShowtimeStartTime { get; set; }
        public List<string> Seats { get; set; } = new();
        public string? SeatTypes { get; set; }
        public decimal TicketSubtotal { get; set; }
        public decimal ComboSubtotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string PaymentMethod { get; set; } = "Tiền mặt";
        public decimal? CashGiven { get; set; }
        public decimal? CashChange { get; set; }
        public List<PrintableComboItemDto> Combos { get; set; } = new();
        public string CashierName { get; set; } = string.Empty;
        public string CounterCode { get; set; } = "POS-01";
        public DateTime PrintTime { get; set; } = DateTime.UtcNow;
        public string QRCodeUrl { get; set; } = string.Empty;
        public bool IsReprint { get; set; } = false;
        public string? ReprintReason { get; set; }
    }
}
