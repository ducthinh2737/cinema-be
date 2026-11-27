using System;

namespace CinemaBooking.API.Models.AIChat
{
    public class AIChatToolLog
    {
        public int LogId { get; set; }
        public int SessionId { get; set; }
        public AIChatSession Session { get; set; } = null!;

        public string ToolName { get; set; } = string.Empty;
        public string? ArgumentsJson { get; set; }
        public string? ResultJson { get; set; }
        public bool IsSuccess { get; set; }
        public string? ErrorMessage { get; set; }
        public long ExecutionDurationMs { get; set; }
        public DateTime ExecutedAt { get; set; } = DateTime.UtcNow;
    }
}
