using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CinemaBooking.API.DTOs.Showtimes
{
    public class FlexibleDateTimeConverter : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            if (reader.TokenType == JsonTokenType.String)
            {
                var str = reader.GetString();
                if (string.IsNullOrWhiteSpace(str))
                    return null;

                if (DateTime.TryParse(str, out var dt))
                    return dt;

                if (TimeSpan.TryParse(str, out var ts))
                    return DateTime.Today.Add(ts);
            }

            return reader.GetDateTime();
        }

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value.HasValue)
                writer.WriteStringValue(value.Value.ToString("yyyy-MM-ddTHH:mm:ss"));
            else
                writer.WriteNullValue();
        }
    }

    public class PricingRuleCreateUpdateDto
    {
        public string? Name { get; set; }
        public string RuleType { get; set; } = "BASE_PRICE"; // "BASE_PRICE" | "SURCHARGE" | "DISCOUNT"
        public string SeatType { get; set; } = "ALL"; // "GHẾ THƯỜNG" | "GHẾ VIP" | "GHẾ ĐÔI" | "ALL"
        public string HallType { get; set; } = "ALL"; // "STANDARD" | "VIP" | "IMAX" | "3D" | "4DX" | "ALL"
        public string DayType { get; set; } = "ALL"; // "WEEKDAY" | "WEEKEND" | "HOLIDAY" | "ALL"
        public string? TimeSlot { get; set; } // "ALL" or custom string
        public string? StartTime { get; set; } // "HH:mm" or "HH:mm:ss" or null
        public string? EndTime { get; set; } // "HH:mm" or "HH:mm:ss" or null
        public int? CinemaId { get; set; } // null = all cinemas
        public int? MovieId { get; set; } // null = all movies
        public decimal BasePrice { get; set; }
        public string Status { get; set; } = "ACTIVE"; // "ACTIVE" | "INACTIVE"
        public int Priority { get; set; } = 1;
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }

    public class PricingRuleStatusUpdateDto
    {
        public string Status { get; set; } = "ACTIVE";
    }

    public class PricingComputeRequestDto
    {
        public string SeatType { get; set; } = null!;
        public int? SeatTypeId { get; set; }
        public int HallId { get; set; }
        public int MovieId { get; set; }
        public int ShowtimeId { get; set; }

        [JsonConverter(typeof(FlexibleDateTimeConverter))]
        public DateTime? StartTime { get; set; }

        [JsonConverter(typeof(FlexibleDateTimeConverter))]
        public DateTime? ShowtimeDate { get; set; }

        public int? CinemaId { get; set; }
        public string? MovieFormat { get; set; }
        public bool IncludeBreakdown { get; set; } = true;
    }

    public class PricingComputeResponseDto
    {
        public decimal FinalPrice { get; set; }
        public bool IsSeatTypeAvailable { get; set; }
        public PricingRuleDto? MatchedRule { get; set; }
        public List<PricingRuleDto> MatchedRules { get; set; } = new List<PricingRuleDto>();
        public List<string> Breakdown { get; set; } = new List<string>();

        // Structured Log Details
        public int? MatchedRuleId { get; set; }
        public decimal BasePrice { get; set; }
        public decimal TotalSurcharges { get; set; }
        public decimal TotalDiscounts { get; set; }
        public decimal SeatSurcharge { get; set; }
        public decimal HallSurcharge { get; set; }
        public decimal OtherSurcharges { get; set; }
        public decimal AppliedMultiplier { get; set; } = 1;

        public List<RuleApplicationDetailDto> AppliedRules { get; set; } = new List<RuleApplicationDetailDto>();
        public List<string> RejectionReasons { get; set; } = new List<string>();

        public string ContextSeatType { get; set; } = string.Empty;
        public string ContextHallType { get; set; } = string.Empty;
        public string ContextDayType { get; set; } = string.Empty;
        public string ContextTimeSlot { get; set; } = string.Empty;
        public int? ContextCinemaId { get; set; }
        public string? ContextCinemaName { get; set; }
        public string? ContextMovieTitle { get; set; }
        public string? ContextMovieFormat { get; set; }

        // Pricing Engine Simulator & Breakdown Extensions
        public decimal EnginePrice { get; set; }
        public bool IsPriceOverride { get; set; }
        public decimal? CustomPrice { get; set; }
        public string? PriceOverrideExplanation { get; set; }

        public decimal TimeSlotSurcharge { get; set; }
        public decimal DayTypeAdjustment { get; set; }
        public decimal HallTypeSurcharge { get; set; }
        public decimal SeatTypeSurcharge { get; set; }

        public List<string> Warnings { get; set; } = new List<string>();
        public List<EvaluatedRuleDto> EvaluatedRules { get; set; } = new List<EvaluatedRuleDto>();
        public List<PricingBreakdownTableItemDto> BreakdownTable { get; set; } = new List<PricingBreakdownTableItemDto>();
        public PricingStepBreakdownDto StepBreakdown { get; set; } = new PricingStepBreakdownDto();
    }

    public class PricingStepBreakdownDto
    {
        public Step1BasePriceDto Step1BasePrice { get; set; } = new();
        public Step2TimeSlotDto Step2TimeSlot { get; set; } = new();
        public Step3DayTypeDto Step3DayType { get; set; } = new();
        public Step4HallAndFormatDto Step4HallAndFormat { get; set; } = new();
        public Step5SeatTypeDto Step5SeatType { get; set; } = new();
        public Step6FinalCalculationDto Step6FinalCalculation { get; set; } = new();
    }

    public class Step1BasePriceDto
    {
        public decimal BasePrice { get; set; }
        public int? RuleId { get; set; }
        public string? RuleName { get; set; }
        public int Priority { get; set; }
        public string Scope { get; set; } = "Toàn hệ thống";
        public string Status { get; set; } = "APPLIED";
        public string Reason { get; set; } = string.Empty;
    }

    public class Step2TimeSlotDto
    {
        public string StartTime { get; set; } = string.Empty;
        public string? MatchedSlotRange { get; set; }
        public decimal Amount { get; set; }
        public int? RuleId { get; set; }
        public string? RuleName { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public class Step3DayTypeDto
    {
        public string DayType { get; set; } = "WEEKDAY"; // WEEKDAY, WEEKEND, HOLIDAY
        public string DayName { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public int? RuleId { get; set; }
        public string? RuleName { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public class Step4HallAndFormatDto
    {
        public string HallType { get; set; } = string.Empty;
        public string? MovieFormat { get; set; }
        public decimal Amount { get; set; }
        public int? RuleId { get; set; }
        public string? RuleName { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public class Step5SeatTypeDto
    {
        public string SeatType { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public int? RuleId { get; set; }
        public string? RuleName { get; set; }
        public bool IsSeatAvailableInHall { get; set; } = true;
        public string Reason { get; set; } = string.Empty;
    }

    public class Step6FinalCalculationDto
    {
        public decimal BasePrice { get; set; }
        public decimal TotalSurcharges { get; set; }
        public decimal TotalDiscounts { get; set; }
        public decimal EnginePrice { get; set; }
        public decimal FinalPrice { get; set; }
        public string Formula { get; set; } = string.Empty;
        public bool IsPriceOverride { get; set; }
        public decimal? CustomPrice { get; set; }
        public string? Explanation { get; set; }
    }

    public class PricingBreakdownTableItemDto
    {
        public string Component { get; set; } = string.Empty;
        public string RuleApplied { get; set; } = string.Empty;
        public decimal AdjustmentValue { get; set; }
        public string AdjustmentType { get; set; } = "BASE"; // "BASE", "SURCHARGE", "DISCOUNT", "OVERRIDE", "FINAL"
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = "APPLIED"; // "APPLIED", "NOT_APPLIED", "OVERRIDDEN"
    }

    public class EvaluatedRuleDto
    {
        public int RuleId { get; set; }
        public string? Name { get; set; }
        public string RuleType { get; set; } = string.Empty;
        public string SeatType { get; set; } = "ALL";
        public string HallType { get; set; } = "ALL";
        public string DayType { get; set; } = "ALL";
        public string? TimeSlot { get; set; }
        public string? StartTime { get; set; }
        public string? EndTime { get; set; }
        public int? CinemaId { get; set; }
        public string? CinemaName { get; set; }
        public int? MovieId { get; set; }
        public string? MovieTitle { get; set; }
        public decimal BasePrice { get; set; }
        public int Priority { get; set; }
        public string Status { get; set; } = "ACTIVE";
        public bool IsMatched { get; set; }
        public bool IsApplied { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public class RuleApplicationDetailDto
    {
        public int RuleId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string RuleType { get; set; } = string.Empty; // BASE_PRICE, SURCHARGE, DISCOUNT
        public decimal Amount { get; set; }
        public string Description { get; set; } = string.Empty;
    }

    public class PricingRuleDto
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string RuleType { get; set; } = "BASE_PRICE";
        public string SeatType { get; set; } = null!;
        public string HallType { get; set; } = null!;
        public string DayType { get; set; } = null!;
        public string TimeSlot { get; set; } = null!;
        public string? StartTime { get; set; }
        public string? EndTime { get; set; }
        public int? CinemaId { get; set; }
        public string? CinemaName { get; set; }
        public int? MovieId { get; set; }
        public string? MovieTitle { get; set; }
        public decimal BasePrice { get; set; }
        public string Status { get; set; } = null!;
        public int Priority { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class CloneRulesToCinemaRequestDto
    {
        public int TargetCinemaId { get; set; }
        public int? SourceCinemaId { get; set; }
        public bool OnlyBasePrice { get; set; } = true;
    }

    public class CloneRulesResponseDto
    {
        public int ClonedCount { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<PricingRuleDto> ClonedRules { get; set; } = new();
    }
}
