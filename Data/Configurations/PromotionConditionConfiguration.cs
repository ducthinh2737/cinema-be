using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using CinemaBooking.API.Models.Promotions;

namespace CinemaBooking.API.Data.Configurations
{
    public class PromotionConditionConfiguration : IEntityTypeConfiguration<PromotionCondition>
    {
        public void Configure(EntityTypeBuilder<PromotionCondition> builder)
        {
            builder.HasKey(c => c.PromotionConditionId);
            builder.Property(c => c.ApplyType).IsRequired().HasMaxLength(30).HasConversion<string>();
            builder.Property(c => c.DaysOfWeek).HasMaxLength(150);

            // Scopes
            builder.Property(c => c.CinemaId);
            builder.Property(c => c.SeatTypeId);
            builder.Property(c => c.HallTypeId);

            // Optional time constraints
            builder.Property(c => c.StartHour);
            builder.Property(c => c.EndHour);
        }
    }
}
