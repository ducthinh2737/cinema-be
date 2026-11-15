using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using CinemaBooking.API.Data;
using CinemaBooking.API.Models.Promotions;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Users;
using CinemaBooking.API.DTOs.Promotions;
using CinemaBooking.API.Repositories.Interfaces;

namespace CinemaBooking.API.Repositories.Implementations
{
    public class PromotionRepository : IPromotionRepository
    {
        private readonly CinemaDbContext _context;

        public PromotionRepository(CinemaDbContext context)
        {
            _context = context;
        }

        public async Task<(IEnumerable<Promotion> Promotions, int TotalCount)> GetPagedPromotionsAsync(PromotionQueryParameters queryParams)
        {
            var query = _context.Promotions
                .Include(p => p.PromotionConditions)
                    .ThenInclude(c => c.Cinema)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(queryParams.Search))
            {
                var term = queryParams.Search.Trim();
                query = query.Where(p => p.PromoCode.Contains(term) || p.Name.Contains(term) || (p.Description != null && p.Description.Contains(term)));
            }

            if (queryParams.IsActive.HasValue)
            {
                query = query.Where(p => p.IsActive == queryParams.IsActive.Value);
            }

            if (!string.IsNullOrWhiteSpace(queryParams.DiscountType))
            {
                if (Enum.TryParse<PromotionType>(queryParams.DiscountType, true, out var promoType))
                {
                    query = query.Where(p => p.DiscountType == promoType);
                }
            }

            if (!string.IsNullOrWhiteSpace(queryParams.Status))
            {
                var now = DateTime.UtcNow;
                var status = queryParams.Status.Trim();

                if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(p => p.IsActive && p.StartDate <= now && p.EndDate >= now && (p.MaxUsage == 0 || p.CurrentUsage < p.MaxUsage));
                }
                else if (string.Equals(status, "Scheduled", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(p => p.IsActive && p.StartDate > now);
                }
                else if (string.Equals(status, "Expired", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(p => p.EndDate < now || (p.MaxUsage > 0 && p.CurrentUsage >= p.MaxUsage));
                }
                else if (string.Equals(status, "Paused", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(p => !p.IsActive);
                }
                else if (string.Equals(status, "Draft", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(p => p.Status == "Draft" || (!p.IsActive && p.CurrentUsage == 0));
                }
            }

            if (queryParams.CinemaId.HasValue && queryParams.CinemaId.Value > 0)
            {
                var cid = queryParams.CinemaId.Value;
                // Promotion applies if it has no cinema conditions OR has a condition matching the cinema
                query = query.Where(p => !p.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.Cinema) 
                                      || p.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.Cinema && c.CinemaId == cid));
            }

            int totalCount = await query.CountAsync();
            var promotions = await query
                .OrderByDescending(p => p.CreatedAt)
                .Skip((queryParams.PageNumber - 1) * queryParams.PageSize)
                .Take(queryParams.PageSize)
                .ToListAsync();

            return (promotions, totalCount);
        }

        public async Task<Promotion?> GetPromotionByIdAsync(int id)
        {
            return await _context.Promotions
                .Include(p => p.PromotionConditions)
                    .ThenInclude(c => c.Cinema)
                .FirstOrDefaultAsync(p => p.PromotionId == id);
        }

        public async Task<Promotion?> GetPromotionByCodeAsync(string code)
        {
            var normalized = code.Trim().ToLower();
            return await _context.Promotions
                .Include(p => p.PromotionConditions)
                    .ThenInclude(c => c.Cinema)
                .FirstOrDefaultAsync(p => p.PromoCode.ToLower() == normalized);
        }

        public async Task AddPromotionAsync(Promotion promotion)
        {
            await _context.Promotions.AddAsync(promotion);
        }

        public Task UpdatePromotionAsync(Promotion promotion)
        {
            _context.Promotions.Update(promotion);
            return Task.CompletedTask;
        }

        public Task DeletePromotionAsync(Promotion promotion)
        {
            promotion.IsDeleted = true;
            promotion.DeletedAt = DateTime.UtcNow;
            _context.Promotions.Update(promotion);
            return Task.CompletedTask;
        }

        // User Promotion
        public async Task<UserPromotion?> GetUserPromotionAsync(int userId, int promotionId)
        {
            return await _context.UserPromotions
                .FirstOrDefaultAsync(up => up.UserId == userId && up.PromotionId == promotionId);
        }

        public async Task<int> GetUserPromotionUsageCountAsync(int userId, int promotionId)
        {
            return await _context.UserPromotions
                .CountAsync(up => up.UserId == userId && up.PromotionId == promotionId && up.IsUsed);
        }

        public async Task AddUserPromotionAsync(UserPromotion userPromotion)
        {
            await _context.UserPromotions.AddAsync(userPromotion);
        }

        public Task UpdateUserPromotionAsync(UserPromotion userPromotion)
        {
            _context.UserPromotions.Update(userPromotion);
            return Task.CompletedTask;
        }

        // Booking & BookingPromotion
        public async Task<Booking?> GetBookingByIdAsync(int bookingId)
        {
            return await _context.Bookings
                .Include(b => b.User).ThenInclude(u => u.MemberTier)
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat).ThenInclude(s => s.SeatType)
                .Include(b => b.OrderCombos).ThenInclude(oc => oc.Combo)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.HallType)
                .Include(b => b.Payments)
                .FirstOrDefaultAsync(b => b.BookingId == bookingId);
        }

        public Task UpdateBookingAsync(Booking booking)
        {
            _context.Bookings.Update(booking);
            return Task.CompletedTask;
        }

        public async Task AddBookingPromotionAsync(BookingPromotion bookingPromotion)
        {
            await _context.BookingPromotions.AddAsync(bookingPromotion);
        }

        public async Task RemoveBookingPromotionsByBookingIdAsync(int bookingId)
        {
            var oldLinks = await _context.BookingPromotions.Where(bp => bp.BookingId == bookingId).ToListAsync();
            if (oldLinks.Any())
            {
                _context.BookingPromotions.RemoveRange(oldLinks);
            }
        }

        public async Task<bool> PromoCodeExistsAsync(string code, int? excludeId = null)
        {
            var normalized = code.Trim().ToUpper();
            return await _context.Promotions
                .AnyAsync(p => p.PromoCode.ToUpper() == normalized && (!excludeId.HasValue || p.PromotionId != excludeId.Value));
        }

        public async Task<int> GetActiveReservationsCountAsync(int promotionId, int? excludeBookingId = null)
        {
            var threshold = DateTime.UtcNow.AddMinutes(-5);
            return await _context.Bookings
                .CountAsync(b => b.PromotionId == promotionId 
                    && b.BookingStatus == "Pending" 
                    && b.CreatedAt >= threshold 
                    && (!excludeBookingId.HasValue || b.BookingId != excludeBookingId.Value));
        }

        public async Task<int> GetUserActiveReservationsCountAsync(int userId, int promotionId, int? excludeBookingId = null)
        {
            var threshold = DateTime.UtcNow.AddMinutes(-5);
            return await _context.Bookings
                .CountAsync(b => b.UserId == userId 
                    && b.PromotionId == promotionId 
                    && b.BookingStatus == "Pending" 
                    && b.CreatedAt >= threshold 
                    && (!excludeBookingId.HasValue || b.BookingId != excludeBookingId.Value));
        }

        public async Task<bool> HasBookingUsageAsync(int promotionId)
        {
            return await _context.Bookings.AnyAsync(b => b.PromotionId == promotionId && (b.BookingStatus == "Confirmed" || b.BookingStatus == "Paid" || b.BookingStatus == "CheckedIn"))
                || await _context.BookingPromotions.AnyAsync(bp => bp.PromotionId == promotionId)
                || await _context.UserPromotions.AnyAsync(up => up.PromotionId == promotionId && up.IsUsed);
        }

        public async Task<bool> CinemaExistsAsync(int cinemaId) => await _context.Cinemas.AnyAsync(c => c.CinemaId == cinemaId && !c.IsDeleted);
        public async Task<bool> MovieExistsAsync(int movieId) => await _context.Movies.AnyAsync(m => m.Id == movieId && !m.IsDeleted);
        public async Task<bool> ShowtimeExistsAsync(int showtimeId) => await _context.Showtimes.AnyAsync(s => s.ShowtimeId == showtimeId);
        public async Task<bool> SeatTypeExistsAsync(int seatTypeId) => await _context.SeatTypes.AnyAsync(st => st.SeatTypeId == seatTypeId);
        public async Task<bool> HallTypeExistsAsync(int hallTypeId) => await _context.HallTypes.AnyAsync(ht => ht.HallTypeId == hallTypeId);
        public async Task<bool> MemberTierExistsAsync(int memberTierId) => await _context.MemberTiers.AnyAsync(mt => mt.MemberTierId == memberTierId);

        public async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionAsync()
        {
            if (!_context.Database.IsRelational()) return null;
            if (_context.Database.CurrentTransaction != null) return null;
            return await _context.Database.BeginTransactionAsync();
        }

        public async Task LockPromotionForUpdateAsync(int promotionId)
        {
            if (_context.Database.IsRelational())
            {
                // Acquire row-level update lock in SQL Server to serialize concurrent reservations
                await _context.Database.ExecuteSqlRawAsync(
                    "SELECT 1 FROM Promotions WITH (UPDLOCK, ROWLOCK) WHERE PromotionId = {0}",
                    promotionId);
            }
        }

        public async Task CancelPendingPaymentTransactionsAsync(int bookingId)
        {
            var paymentIds = await _context.Payments
                .Where(p => p.BookingId == bookingId && p.PaymentStatus == "Pending")
                .Select(p => p.PaymentId)
                .ToListAsync();

            if (paymentIds.Any())
            {
                var transactions = await _context.PaymentTransactions
                    .Where(pt => paymentIds.Contains(pt.PaymentId) && pt.Status == "Pending")
                    .ToListAsync();

                foreach (var tx in transactions)
                {
                    tx.Status = "Cancelled";
                }
            }
        }

        public async Task<Showtime?> GetShowtimeByIdAsync(int showtimeId)
        {
            return await _context.Showtimes
                .Include(s => s.Movie)
                .Include(s => s.Hall)
                    .ThenInclude(h => h.Cinema)
                .Include(s => s.Hall)
                    .ThenInclude(h => h.HallType)
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId);
        }

        public async Task<User?> GetUserByIdWithTierAsync(int userId)
        {
            return await _context.Users
                .Include(u => u.MemberTier)
                .FirstOrDefaultAsync(u => u.UserId == userId);
        }

        public async Task<PromotionStatisticsDto> GetStatisticsAsync()
        {
            var now = DateTime.UtcNow;
            var allPromos = await _context.Promotions.ToListAsync();

            int total = allPromos.Count;
            int active = allPromos.Count(p => p.IsActive && p.StartDate <= now && p.EndDate >= now && (p.MaxUsage == 0 || p.CurrentUsage < p.MaxUsage));
            int scheduled = allPromos.Count(p => p.IsActive && p.StartDate > now);
            int expired = allPromos.Count(p => p.EndDate < now || (p.MaxUsage > 0 && p.CurrentUsage >= p.MaxUsage));
            int paused = allPromos.Count(p => !p.IsActive);
            int totalUsage = allPromos.Sum(p => p.CurrentUsage);

            decimal totalDiscountGiven = await _context.Bookings
                .Where(b => b.PromotionId != null && b.BookingStatus == "Confirmed")
                .SumAsync(b => b.DiscountAmount);

            return new PromotionStatisticsDto
            {
                TotalPromotions = total,
                ActivePromotions = active,
                ScheduledPromotions = scheduled,
                ExpiredPromotions = expired,
                PausedPromotions = paused,
                TotalUsage = totalUsage,
                TotalDiscountGiven = totalDiscountGiven
            };
        }

        public async Task<bool> SaveChangesAsync()
        {
            return await _context.SaveChangesAsync() > 0;
        }
    }
}
