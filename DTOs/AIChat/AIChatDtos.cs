using System;
using System.Collections.Generic;

namespace CinemaBooking.API.DTOs.AIChat
{
    public class AIChatRequestDto
    {
        public string Message { get; set; } = string.Empty;
        public string? SessionCode { get; set; }
        public string? GuestToken { get; set; }
    }

    public class AIConversationState
    {
        public string? CurrentIntent { get; set; }
        public int? MovieId { get; set; }
        public string? MovieTitle { get; set; }
        public int? CinemaId { get; set; }
        public string? CinemaName { get; set; }
        public int? CityId { get; set; }
        public string? CityName { get; set; }
        public string? Date { get; set; }
        public string? FromTime { get; set; }
        public string? ToTime { get; set; }
        public bool? NearestOnly { get; set; }
        public string? SeatType { get; set; }
        public int? ShowtimeId { get; set; }
        public string? BookingCodeOrId { get; set; }
        public int? TicketCount { get; set; }
        public decimal? Budget { get; set; }
        public string? BudgetType { get; set; } // "Total" | "PerTicket"
        public string? Genre { get; set; }
        public int? GenreId { get; set; }
        public string? AgeRating { get; set; } // "P", "K", "T13", "T16", "T18"
        public int? ViewerAge { get; set; }
        public string? WatchingPurpose { get; set; } // "hẹn hò", "gia đình", "bạn bè", "giải trí"
        public string? MovieFormat { get; set; } // "2D", "3D", "IMAX"
        public bool? WantsCombo { get; set; }
        public List<int>? PreferredComboIds { get; set; }
        public bool? RequiresAdjacentSeats { get; set; }
        public List<int>? RecentMovieIds { get; set; }
        public List<int>? RecentShowtimeIds { get; set; }
        public string? LastResultSummary { get; set; }
        public Dictionary<string, string>? MandatoryConditions { get; set; }
        public Dictionary<string, string>? PreferredConditions { get; set; }
        public DateTime LastUpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class AIChatResponseDto
    {
        public string SessionCode { get; set; } = string.Empty;
        public string? GuestToken { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Role { get; set; } = "assistant";
        public List<AIChatMovieCardDto>? MovieCards { get; set; }
        public List<AIChatShowtimeCardDto>? ShowtimeCards { get; set; }
        public List<AIChatBookingCardDto>? BookingCards { get; set; }
        public List<string> SuggestedQuestions { get; set; } = new();
        public List<string> ExecutedTools { get; set; } = new();
        public long ExecutionDurationMs { get; set; }
        public int AiCallCount { get; set; }
    }

    public class AIChatSessionDto
    {
        public string SessionCode { get; set; } = string.Empty;
        public string? GuestToken { get; set; }
        public string? Title { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public int MessageCount { get; set; }
    }

    public class AIChatMessageDto
    {
        public int MessageId { get; set; }
        public string Role { get; set; } = "user";
        public string Content { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    public class AIChatMovieCardDto
    {
        public int MovieId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string? PosterUrl { get; set; }
        public int Duration { get; set; }
        public double Rating { get; set; }
        public string GenreName { get; set; } = string.Empty;
        public string Status { get; set; } = "NowShowing";
    }

    public class AIChatShowtimeCardDto
    {
        public int ShowtimeId { get; set; }
        public int MovieId { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public string MovieSlug { get; set; } = string.Empty;
        public int CinemaId { get; set; }
        public string CinemaName { get; set; } = string.Empty;
        public string HallName { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public decimal Price { get; set; }
        public int AvailableSeats { get; set; }
    }

    public class AIChatBookingCardDto
    {
        public int BookingId { get; set; }
        public string BookingCode { get; set; } = string.Empty;
        public string MovieTitle { get; set; } = string.Empty;
        public string CinemaName { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public decimal TotalAmount { get; set; }
        public string BookingStatus { get; set; } = string.Empty;
        public List<string> Seats { get; set; } = new();
    }
}
