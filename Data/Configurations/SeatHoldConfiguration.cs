using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using CinemaBooking.API.Models.Bookings;

namespace CinemaBooking.API.Data.Configurations
{
    public class SeatHoldAttemptConfiguration : IEntityTypeConfiguration<SeatHoldAttempt>
    {
        public void Configure(EntityTypeBuilder<SeatHoldAttempt> builder)
        {
            builder.HasKey(a => a.Id);

            builder.Property(a => a.SeatIds).IsRequired().HasMaxLength(500);
            builder.Property(a => a.Status).IsRequired().HasMaxLength(50);
            builder.Property(a => a.ReleaseReason).HasMaxLength(255);

            builder.HasOne(a => a.User)
                   .WithMany()
                   .HasForeignKey(a => a.UserId)
                   .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(a => a.Booking)
                   .WithOne(b => b.SeatHoldAttempt)
                   .HasForeignKey<SeatHoldAttempt>(a => a.BookingId)
                   .OnDelete(DeleteBehavior.SetNull);

            builder.HasOne(a => a.Showtime)
                   .WithMany()
                   .HasForeignKey(a => a.ShowtimeId)
                   .OnDelete(DeleteBehavior.Restrict);

            // Indexes for fast querying & concurrency safety
            builder.HasIndex(a => new { a.UserId, a.StartedAt });
            builder.HasIndex(a => new { a.UserId, a.Status, a.ReleasedAt });
            builder.HasIndex(a => new { a.ShowtimeId, a.Status });
            builder.HasIndex(a => a.BookingId)
                   .IsUnique()
                   .HasFilter("[BookingId] IS NOT NULL");
        }
    }

    public class SeatHoldRestrictionConfiguration : IEntityTypeConfiguration<SeatHoldRestriction>
    {
        public void Configure(EntityTypeBuilder<SeatHoldRestriction> builder)
        {
            builder.HasKey(r => r.Id);

            builder.Property(r => r.RestrictionType).IsRequired().HasMaxLength(100);
            builder.Property(r => r.Reason).IsRequired().HasMaxLength(500);
            builder.Property(r => r.Status).IsRequired().HasMaxLength(50);

            builder.HasOne(r => r.User)
                   .WithMany()
                   .HasForeignKey(r => r.UserId)
                   .OnDelete(DeleteBehavior.Cascade);

            // Indexes for fast lookup of active restrictions
            builder.HasIndex(r => new { r.UserId, r.RestrictedUntil, r.Status });
            builder.HasIndex(r => new { r.UserId, r.Status });
        }
    }
}
