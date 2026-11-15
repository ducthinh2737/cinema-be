using System;
using CinemaBooking.API.Models.Cinemas;
using CinemaBooking.API.Models.Movies;

namespace CinemaBooking.API.Models.Showtimes
{
    public class PricingRule
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string RuleType { get; set; } = "BASE_PRICE"; // "BASE_PRICE" | "SURCHARGE" | "DISCOUNT"
        public string SeatType { get; set; } = "ALL"; // "GHẾ THƯỜNG" | "GHẾ VIP" | "GHẾ ĐÔI" | "ALL"
        public string HallType { get; set; } = "ALL"; // "STANDARD" | "VIP" | "IMAX" | "3D" | "4DX" | "ALL"
        public string DayType { get; set; } = "ALL"; // "WEEKDAY" | "WEEKEND" | "HOLIDAY" | "ALL"
        public string TimeSlot { get; set; } = "ALL"; // Legacy or readable label e.g. "10:30-13:30", "ALL"
        public TimeSpan? StartTime { get; set; } // Giờ bắt đầu
        public TimeSpan? EndTime { get; set; } // Giờ kết thúc
        public int? CinemaId { get; set; } // Phạm vi rạp (null = tất cả rạp)
        public Cinema? Cinema { get; set; }
        public int? MovieId { get; set; } // Phạm vi phim (null = tất cả phim)
        public Movie? Movie { get; set; }
        public decimal BasePrice { get; set; } // Giá nền hoặc Số tiền phụ thu / giảm giá
        public string Status { get; set; } = "ACTIVE"; // "ACTIVE" | "INACTIVE"
        public int Priority { get; set; } = 1;
        public DateTime? StartDate { get; set; } // Ngày bắt đầu hiệu lực
        public DateTime? EndDate { get; set; } // Ngày kết thúc hiệu lực
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
