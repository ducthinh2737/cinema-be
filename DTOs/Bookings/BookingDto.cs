using System;
using System.Collections.Generic;
using CinemaBooking.API.DTOs.Combos;

namespace CinemaBooking.API.DTOs.Bookings
{
    public class BookingDto
    {
        public int BookingId { get; set; }
        public string BookingCode { get; set; } = null!;
        public int UserId { get; set; }
        public string UserEmail { get; set; } = null!;
        public int ShowtimeId { get; set; }
        public string MovieTitle { get; set; } = null!;
        public DateTime StartTime { get; set; }
        public string HallName { get; set; } = null!;
        public string CinemaName { get; set; } = null!;
        public decimal TotalAmount { get; set; }
        public decimal ServiceFee { get; set; }
        public decimal DiscountAmount { get; set; }
        public int? PointsRedeemed { get; set; }
        public decimal? PointsDiscountAmount { get; set; }
        public string BookingStatus { get; set; } = null!;
        public DateTime CreatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public string? QRCodeUrl { get; set; }
        public List<string> Seats { get; set; } = new();
        public List<BookingSeatDto> BookingSeats { get; set; } = new();
        public string? MoviePosterUrl { get; set; }
        public string? MovieBannerUrl { get; set; }
        public int MovieDuration { get; set; }
        public string? CinemaAddress { get; set; }
        public string? PaymentMethod { get; set; }
        public string? TransactionId { get; set; }
        public DateTime? PaymentDate { get; set; }
        public string? PromoCode { get; set; }
        public BookingVoucherDto? Voucher => !string.IsNullOrEmpty(PromoCode) ? new BookingVoucherDto { PromoCode = PromoCode, DiscountAmount = DiscountAmount } : null;
        public List<OrderComboDto> Combos { get; set; } = new();
    }

    public class BookingVoucherDto
    {
        public string PromoCode { get; set; } = null!;
        public decimal DiscountAmount { get; set; }
    }

    public class BookingSeatDto
    {
        public int SeatId { get; set; }
        public string SeatCode { get; set; } = null!;
        public string RowName { get; set; } = null!;
        public int SeatNumber { get; set; }
        public string SeatTypeName { get; set; } = null!;
        public decimal Price { get; set; }
    }

    public class BookingResponseDto : BookingDto
    {
        public string? PaymentUrl { get; set; }
    }

    public class BookingCreateDto
    {
        public int ShowtimeId { get; set; }
        public List<int> SeatIds { get; set; } = new();
        public string? PromoCode { get; set; }
        public string? SessionId { get; set; }
        public int? PointsToRedeem { get; set; }
        public List<OrderComboInputDto> Combos { get; set; } = new();
        public int? RemainingSeconds { get; set; }
    }

    public class BookingConfirmDto
    {
        public int BookingId { get; set; }
        public string PaymentMethod { get; set; } = null!;
    }

    public class BookingCancelDto
    {
        public int BookingId { get; set; }
        public string? Reason { get; set; }
    }

    public class BookingApplyDiscountDto
    {
        public string? PromoCode { get; set; }
        public int? PointsToRedeem { get; set; }
    }

    public class BookingRevertHoldDto
    {
        public int BookingId { get; set; }
        public string? SessionId { get; set; }
    }
}
