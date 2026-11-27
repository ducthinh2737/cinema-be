using System;

namespace CinemaBooking.API.Models.AIChat
{
    public class AIKnowledgeArticle
    {
        public int ArticleId { get; set; }
        public string Category { get; set; } = "Policy"; // Policy, FAQ, TicketRules, Refund, Concession
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? Keywords { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
