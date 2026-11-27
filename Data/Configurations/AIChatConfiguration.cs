using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using CinemaBooking.API.Models.AIChat;

namespace CinemaBooking.API.Data.Configurations
{
    public class AIChatSessionConfiguration : IEntityTypeConfiguration<AIChatSession>
    {
        public void Configure(EntityTypeBuilder<AIChatSession> builder)
        {
            builder.ToTable("AIChatSessions");
            builder.HasKey(s => s.SessionId);
            builder.Property(s => s.SessionCode).IsRequired().HasMaxLength(64);
            builder.HasIndex(s => s.SessionCode).IsUnique();
            builder.HasIndex(s => s.UserId);
            builder.Property(s => s.GuestTokenHash).HasMaxLength(64);
            builder.HasIndex(s => s.GuestTokenHash);
            builder.Property(s => s.Title).HasMaxLength(255);
            builder.Property(s => s.StateJson);

            builder.HasOne(s => s.User)
                   .WithMany()
                   .HasForeignKey(s => s.UserId)
                   .OnDelete(DeleteBehavior.SetNull);

            builder.HasMany(s => s.Messages)
                   .WithOne(m => m.Session)
                   .HasForeignKey(m => m.SessionId)
                   .OnDelete(DeleteBehavior.Cascade);

            builder.HasMany(s => s.ToolLogs)
                   .WithOne(l => l.Session)
                   .HasForeignKey(l => l.SessionId)
                   .OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class AIChatMessageConfiguration : IEntityTypeConfiguration<AIChatMessage>
    {
        public void Configure(EntityTypeBuilder<AIChatMessage> builder)
        {
            builder.ToTable("AIChatMessages");
            builder.HasKey(m => m.MessageId);
            builder.Property(m => m.Role).IsRequired().HasMaxLength(20);
            builder.Property(m => m.Content).IsRequired();
            builder.Property(m => m.ToolCallId).HasMaxLength(100);
            builder.Property(m => m.ToolName).HasMaxLength(100);

            builder.HasIndex(m => m.SessionId);
            builder.HasIndex(m => m.CreatedAt);
        }
    }

    public class AIChatToolLogConfiguration : IEntityTypeConfiguration<AIChatToolLog>
    {
        public void Configure(EntityTypeBuilder<AIChatToolLog> builder)
        {
            builder.ToTable("AIChatToolLogs");
            builder.HasKey(l => l.LogId);
            builder.Property(l => l.ToolName).IsRequired().HasMaxLength(100);

            builder.HasIndex(l => l.SessionId);
            builder.HasIndex(l => l.ExecutedAt);
        }
    }

    public class AIKnowledgeArticleConfiguration : IEntityTypeConfiguration<AIKnowledgeArticle>
    {
        public void Configure(EntityTypeBuilder<AIKnowledgeArticle> builder)
        {
            builder.ToTable("AIKnowledgeArticles");
            builder.HasKey(a => a.ArticleId);
            builder.Property(a => a.Category).IsRequired().HasMaxLength(50);
            builder.Property(a => a.Title).IsRequired().HasMaxLength(255);
            builder.Property(a => a.Content).IsRequired();
            builder.Property(a => a.Keywords).HasMaxLength(500);

            builder.HasIndex(a => a.Category);
            builder.HasIndex(a => a.IsActive);
        }
    }
}
