using System;
using System.Collections.Generic;

namespace CinemaBooking.API.DTOs.Promotions
{
    public class PromotionConditionDto
    {
        public int PromotionConditionId { get; set; }
        public string ApplyType { get; set; } = null!; // All, Movie, Showtime, GoldenHour, MemberLevel, Cinema, SeatType, HallType
        public int? MovieId { get; set; }
        public string? MovieTitle { get; set; }
        public int? ShowtimeId { get; set; }
        public int? MemberLevelId { get; set; }
        public string? MemberLevelName { get; set; }
        public int? CinemaId { get; set; }
        public string? CinemaName { get; set; }
        public int? SeatTypeId { get; set; }
        public string? SeatTypeName { get; set; }
        public int? HallTypeId { get; set; }
        public string? HallTypeName { get; set; }
        public TimeSpan? StartHour { get; set; }
        public TimeSpan? EndHour { get; set; }
        public string? DaysOfWeek { get; set; }
    }

    public class PromotionConditionCreateDto
    {
        public string ApplyType { get; set; } = null!;
        public int? MovieId { get; set; }
        public int? ShowtimeId { get; set; }
        public int? MemberLevelId { get; set; }
        public int? CinemaId { get; set; }
        public int? SeatTypeId { get; set; }
        public int? HallTypeId { get; set; }
        public TimeSpan? StartHour { get; set; }
        public TimeSpan? EndHour { get; set; }
        public string? DaysOfWeek { get; set; }
    }

    public class PromotionDto
    {
        public int PromotionId { get; set; }
        public string PromoCode { get; set; } = null!;
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string DiscountType { get; set; } = null!; // Percentage, FixedAmount, SpecialPrice, Combo
        public decimal DiscountValue { get; set; }
        public decimal? MaxDiscountAmount { get; set; }
        public decimal? MinimumOrderValue { get; set; }
        public decimal? MaxDiscountPercentOfOrder { get; set; }
        public decimal? MinimumPayableAmount { get; set; }
        public bool AllowZeroPayment { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public int MaxUsage { get; set; }
        public int CurrentUsage { get; set; }
        public int MaxUsagePerUser { get; set; } = 1;
        public string? ImageUrl { get; set; }
        public string Status { get; set; } = "Active"; // Draft, Scheduled, Active, Paused, Expired
        public bool IsAutoApply { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<PromotionConditionDto> PromotionConditions { get; set; } = new();
    }

    public class PromotionCreateDto
    {
        public string PromoCode { get; set; } = null!;
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string DiscountType { get; set; } = null!; // Percentage, FixedAmount, SpecialPrice, Combo
        public decimal DiscountValue { get; set; }
        public decimal? MaxDiscountAmount { get; set; }
        public decimal? MinimumOrderValue { get; set; }
        public decimal? MaxDiscountPercentOfOrder { get; set; }
        public decimal? MinimumPayableAmount { get; set; }
        public bool AllowZeroPayment { get; set; } = false;
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public int MaxUsage { get; set; }
        public int MaxUsagePerUser { get; set; } = 1;
        public string? ImageUrl { get; set; }
        public string? Status { get; set; } // Draft, Scheduled, Active, Paused
        public bool IsAutoApply { get; set; }
        public bool IsActive { get; set; } = true;
        public List<PromotionConditionCreateDto> PromotionConditions { get; set; } = new();
    }

    public class PromotionUpdateDto
    {
        public string PromoCode { get; set; } = null!;
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string DiscountType { get; set; } = null!; // Percentage, FixedAmount, SpecialPrice, Combo
        public decimal DiscountValue { get; set; }
        public decimal? MaxDiscountAmount { get; set; }
        public decimal? MinimumOrderValue { get; set; }
        public decimal? MaxDiscountPercentOfOrder { get; set; }
        public decimal? MinimumPayableAmount { get; set; }
        public bool AllowZeroPayment { get; set; } = false;
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public int MaxUsage { get; set; }
        public int MaxUsagePerUser { get; set; } = 1;
        public string? ImageUrl { get; set; }
        public string? Status { get; set; }
        public bool IsAutoApply { get; set; }
        public bool IsActive { get; set; }
        public List<PromotionConditionCreateDto> PromotionConditions { get; set; } = new();
    }

    public class PromotionQueryParameters
    {
        public string? Search { get; set; }
        public bool? IsActive { get; set; }
        public string? DiscountType { get; set; }
        public string? Status { get; set; } // Draft, Scheduled, Active, Paused, Expired
        public int? CinemaId { get; set; }
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 10;
    }

    public class PromotionValidateDto
    {
        public string PromoCode { get; set; } = null!;
        public int? UserId { get; set; }
        public decimal OrderAmount { get; set; }
        public decimal? PointsDiscountAmount { get; set; }
        public int? MovieId { get; set; }
        public int? ShowtimeId { get; set; }
        public int? MemberLevelId { get; set; }
        public int? CinemaId { get; set; }
        public int? SeatCount { get; set; }
        public List<int>? SeatTypeIds { get; set; }
        public int? HallTypeId { get; set; }
        public int? BookingId { get; set; }
    }

    public class PromotionValidateResultDto
    {
        public bool IsValid { get; set; }
        public string Message { get; set; } = null!;
        public decimal DiscountAmount { get; set; }
        public decimal FinalAmount { get; set; }
    }

    public class PromotionApplyDto
    {
        public string PromoCode { get; set; } = null!;
        public int BookingId { get; set; }
    }

    public class PromotionApplyResultDto
    {
        public bool IsSuccess { get; set; }
        public string Message { get; set; } = null!;
        public decimal DiscountAmount { get; set; }
        public decimal NewTotalAmount { get; set; }
    }

    public class PromotionStatisticsDto
    {
        public int TotalPromotions { get; set; }
        public int ActivePromotions { get; set; }
        public int ScheduledPromotions { get; set; }
        public int ExpiredPromotions { get; set; }
        public int PausedPromotions { get; set; }
        public int TotalUsage { get; set; }
        public decimal TotalDiscountGiven { get; set; }
    }
}
