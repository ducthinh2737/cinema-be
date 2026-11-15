using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using CinemaBooking.API.Models.Bookings;

namespace CinemaBooking.API.Data.Configurations
{
    public class GroupSaleRequestConfiguration : IEntityTypeConfiguration<GroupSaleRequest>
    {
        public void Configure(EntityTypeBuilder<GroupSaleRequest> builder)
        {
            builder.HasKey(g => g.Id);

            builder.Property(g => g.RequestCode).HasMaxLength(50);
            builder.Property(g => g.FullName).HasMaxLength(150).IsRequired();
            builder.Property(g => g.PhoneNumber).HasMaxLength(30).IsRequired();
            builder.Property(g => g.Email).HasMaxLength(150);
            builder.Property(g => g.CompanyName).HasMaxLength(250);
            builder.Property(g => g.MovieTitle).HasMaxLength(250);
            builder.Property(g => g.Status).HasMaxLength(50).IsRequired();
            builder.Property(g => g.ApprovalStatus).HasMaxLength(50).IsRequired().HasDefaultValue("NotRequired");
            builder.Property(g => g.PaymentStatus).HasMaxLength(50).IsRequired();
            builder.Property(g => g.TicketStatus).HasMaxLength(50).IsRequired();
            builder.Property(g => g.RescheduleStatus).HasMaxLength(50).HasDefaultValue("None");

            builder.HasOne(g => g.User)
                .WithMany()
                .HasForeignKey(g => g.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.Cinema)
                .WithMany()
                .HasForeignKey(g => g.CinemaId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.Showtime)
                .WithMany()
                .HasForeignKey(g => g.ShowtimeId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.AssignedHall)
                .WithMany()
                .HasForeignKey(g => g.AssignedHallId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.ProposedHall)
                .WithMany()
                .HasForeignKey(g => g.ProposedHallId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.RescheduleTargetShowtime)
                .WithMany()
                .HasForeignKey(g => g.RescheduleTargetShowtimeId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.RescheduleTargetHall)
                .WithMany()
                .HasForeignKey(g => g.RescheduleTargetHallId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.RescheduleReviewedByUser)
                .WithMany()
                .HasForeignKey(g => g.RescheduleReviewedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.AssignedStaff)
                .WithMany()
                .HasForeignKey(g => g.AssignedStaffId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.ApprovedByUser)
                .WithMany()
                .HasForeignKey(g => g.ApprovedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(g => g.ConfirmedBooking)
                .WithMany()
                .HasForeignKey(g => g.ConfirmedBookingId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasMany(g => g.Items)
                .WithOne(i => i.GroupSaleRequest)
                .HasForeignKey(i => i.GroupSaleRequestId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasMany(g => g.Payments)
                .WithOne(p => p.GroupSaleRequest)
                .HasForeignKey(p => p.GroupSaleRequestId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasMany(g => g.Logs)
                .WithOne(l => l.GroupSaleRequest)
                .HasForeignKey(l => l.GroupSaleRequestId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class GroupBookingItemConfiguration : IEntityTypeConfiguration<GroupBookingItem>
    {
        public void Configure(EntityTypeBuilder<GroupBookingItem> builder)
        {
            builder.HasKey(i => i.Id);
            builder.Property(i => i.ItemName).HasMaxLength(200).IsRequired();

            builder.HasOne(i => i.Combo)
                .WithMany()
                .HasForeignKey(i => i.ComboId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }

    public class GroupBookingPaymentConfiguration : IEntityTypeConfiguration<GroupBookingPayment>
    {
        public void Configure(EntityTypeBuilder<GroupBookingPayment> builder)
        {
            builder.HasKey(p => p.Id);
            builder.Property(p => p.PaymentCode).HasMaxLength(100).IsRequired();
            builder.Property(p => p.PaymentType).HasMaxLength(50).IsRequired();
            builder.Property(p => p.PaymentMethod).HasMaxLength(50).IsRequired();
            builder.Property(p => p.Status).HasMaxLength(50).IsRequired();

            builder.HasOne(p => p.ConfirmedByUser)
                .WithMany()
                .HasForeignKey(p => p.ConfirmedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }

    public class GroupBookingLogConfiguration : IEntityTypeConfiguration<GroupBookingLog>
    {
        public void Configure(EntityTypeBuilder<GroupBookingLog> builder)
        {
            builder.HasKey(l => l.Id);
            builder.Property(l => l.Action).HasMaxLength(100).IsRequired();
            builder.Property(l => l.PreviousStatus).HasMaxLength(50);
            builder.Property(l => l.NewStatus).HasMaxLength(50);

            builder.HasOne(l => l.User)
                .WithMany()
                .HasForeignKey(l => l.UserId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }
}
