using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using CinemaBooking.API.Data;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Enums;
using CinemaBooking.API.Models.SeatHoldPolicy;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.Services.Implementations
{
    public class SeatHoldPolicyService : ISeatHoldPolicyService
    {
        private readonly CinemaDbContext _context;
        private readonly SeatHoldPolicyOptions _options;
        private readonly ILogger<SeatHoldPolicyService> _logger;

        public SeatHoldPolicyService(
            CinemaDbContext context,
            IOptions<SeatHoldPolicyOptions> options,
            ILogger<SeatHoldPolicyService> logger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _options = options?.Value ?? new SeatHoldPolicyOptions();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<SeatHoldValidationResult> ValidateHoldRequestAsync(
            int userId,
            int showtimeId,
            IReadOnlyCollection<int> seatIds,
            CancellationToken cancellationToken = default)
        {
            // 1. Check max seats per booking
            if (seatIds == null || seatIds.Count == 0)
            {
                return SeatHoldValidationResult.Denied("SEAT_HOLD_EMPTY", "Bạn phải chọn ít nhất một ghế để đặt.");
            }

            if (seatIds.Count > _options.MaxSeatsPerBooking)
            {
                _logger.LogWarning("User {UserId} attempted to hold {Count} seats, exceeding limit of {Max}", userId, seatIds.Count, _options.MaxSeatsPerBooking);
                return SeatHoldValidationResult.Denied(
                    "SEAT_HOLD_LIMIT_EXCEEDED",
                    $"Bạn chỉ được chọn tối đa {_options.MaxSeatsPerBooking} ghế cho mỗi lần đặt vé."
                );
            }

            var now = DateTime.UtcNow;

            // 2. Check if user is currently restricted
            var activeRestriction = await _context.SeatHoldRestrictions
                .Where(r => r.UserId == userId && r.Status == "Active")
                .OrderByDescending(r => r.RestrictedUntil)
                .FirstOrDefaultAsync(cancellationToken);

            if (activeRestriction != null)
            {
                if (activeRestriction.RestrictedUntil > now)
                {
                    var retryAfterSeconds = (int)Math.Max(1, Math.Ceiling((activeRestriction.RestrictedUntil - now).TotalSeconds));
                    _logger.LogWarning("User {UserId} is restricted from holding seats until {RestrictedUntil} UTC ({Remaining}s remaining)",
                        userId, activeRestriction.RestrictedUntil, retryAfterSeconds);

                    return SeatHoldValidationResult.Denied(
                        "SEAT_HOLD_RESTRICTED",
                        "Bạn đã có nhiều lượt giữ ghế hết hạn trong thời gian ngắn. Để đảm bảo công bằng, hệ thống tạm ngừng giữ ghế mới trong 15 phút.",
                        restrictedUntil: activeRestriction.RestrictedUntil,
                        retryAfterSeconds: retryAfterSeconds
                    );
                }
                else
                {
                    // Restriction expired, mark as expired
                    activeRestriction.Status = "Expired";
                    activeRestriction.UpdatedAt = now;
                    await _context.SaveChangesAsync(cancellationToken);
                }
            }

            // 3. Check for existing active pending bookings against MaxActiveHoldsPerUser (0 means unlimited)
            if (_options.MaxActiveHoldsPerUser > 0)
            {
                var activePendingCount = await _context.Bookings
                    .AsNoTracking()
                    .Where(b => b.UserId == userId && b.BookingStatus == BookingStatus.Pending.ToString() &&
                                (b.ExpiresAt != null ? b.ExpiresAt > now : b.CreatedAt > now.AddMinutes(-_options.HoldDurationMinutes)))
                    .CountAsync(cancellationToken);

                if (activePendingCount >= _options.MaxActiveHoldsPerUser)
                {
                    var latestBooking = await _context.Bookings
                        .AsNoTracking()
                        .Where(b => b.UserId == userId && b.BookingStatus == BookingStatus.Pending.ToString() &&
                                    (b.ExpiresAt != null ? b.ExpiresAt > now : b.CreatedAt > now.AddMinutes(-_options.HoldDurationMinutes)))
                        .OrderByDescending(b => b.CreatedAt)
                        .FirstOrDefaultAsync(cancellationToken);

                    _logger.LogWarning("User {UserId} reached max active pending bookings limit ({Count}/{Max})",
                        userId, activePendingCount, _options.MaxActiveHoldsPerUser);

                    return SeatHoldValidationResult.Denied(
                        "ACTIVE_BOOKING_EXISTS",
                        $"Bạn đang có {activePendingCount} đơn đặt vé chưa hoàn tất (tối đa {_options.MaxActiveHoldsPerUser} đơn cùng lúc). Vui lòng tiếp tục thanh toán hoặc hủy bớt đơn cũ trước khi đặt thêm.",
                        activeBookingId: latestBooking?.BookingId,
                        activeBookingCode: latestBooking?.BookingCode
                    );
                }
            }

            // 4. Check same-seat cooldown (5 minutes)
            var cooldownThreshold = now.AddMinutes(-_options.SameSeatCooldownMinutes);
            var recentExpiredAttempts = await _context.SeatHoldAttempts
                .AsNoTracking()
                .Where(a => a.UserId == userId &&
                            a.ShowtimeId == showtimeId &&
                            a.Status == "Expired" &&
                            a.ReleasedAt != null &&
                            a.ReleasedAt > cooldownThreshold)
                .ToListAsync(cancellationToken);

            if (recentExpiredAttempts.Any())
            {
                var requestedSeatSet = new HashSet<int>(seatIds);
                SeatHoldAttempt? matchedAttempt = null;

                foreach (var attempt in recentExpiredAttempts)
                {
                    var pastSeatIds = ParseSeatIds(attempt.SeatIds);
                    if (pastSeatIds.Any(sId => requestedSeatSet.Contains(sId)))
                    {
                        matchedAttempt = attempt;
                        break;
                    }
                }

                if (matchedAttempt != null && matchedAttempt.ReleasedAt.HasValue)
                {
                    var cooldownUntil = matchedAttempt.ReleasedAt.Value.AddMinutes(_options.SameSeatCooldownMinutes);
                    if (cooldownUntil > now)
                    {
                        var retryAfter = (int)Math.Max(1, Math.Ceiling((cooldownUntil - now).TotalSeconds));
                        _logger.LogWarning("User {UserId} triggered same-seat cooldown for showtime {ShowtimeId}. Retry after {Seconds}s",
                            userId, showtimeId, retryAfter);

                        return SeatHoldValidationResult.Denied(
                            "SAME_SEAT_COOLDOWN",
                            "Ghế này vừa hết hạn giữ trước đó. Vui lòng chờ 5 phút trước khi giữ lại cùng ghế.",
                            restrictedUntil: cooldownUntil,
                            retryAfterSeconds: retryAfter
                        );
                    }
                }
            }

            return SeatHoldValidationResult.Allowed();
        }

        public async Task<SeatHoldAttempt> RecordHoldCreatedAsync(
            int userId,
            int bookingId,
            int showtimeId,
            IReadOnlyCollection<int> seatIds,
            DateTime startedAt,
            DateTime expiresAt,
            CancellationToken cancellationToken = default)
        {
            var existing = await _context.SeatHoldAttempts
                .FirstOrDefaultAsync(a => a.BookingId == bookingId, cancellationToken);

            if (existing != null)
            {
                return existing;
            }

            var attempt = new SeatHoldAttempt
            {
                UserId = userId,
                BookingId = bookingId,
                ShowtimeId = showtimeId,
                SeatIds = string.Join(",", seatIds),
                StartedAt = startedAt,
                ExpiresAt = expiresAt,
                Status = "Active",
                CreatedAt = DateTime.UtcNow
            };

            await _context.SeatHoldAttempts.AddAsync(attempt, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Recorded SeatHoldAttempt for Booking {BookingId}, User {UserId}, Seats: {Seats}, ExpiresAt: {ExpiresAt}",
                bookingId, userId, attempt.SeatIds, expiresAt);

            return attempt;
        }

        public async Task RecordHoldExpiredAsync(
            int bookingId,
            CancellationToken cancellationToken = default)
        {
            var attempt = await _context.SeatHoldAttempts
                .FirstOrDefaultAsync(a => a.BookingId == bookingId, cancellationToken);

            var now = DateTime.UtcNow;

            if (attempt == null)
            {
                // Fallback: If attempt was not recorded earlier, query booking to build attempt
                var booking = await _context.Bookings
                    .Include(b => b.BookingSeats)
                    .FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);

                if (booking != null)
                {
                    attempt = new SeatHoldAttempt
                    {
                        UserId = booking.UserId,
                        BookingId = booking.BookingId,
                        ShowtimeId = booking.ShowtimeId,
                        SeatIds = string.Join(",", booking.BookingSeats.Select(bs => bs.SeatId)),
                        StartedAt = booking.CreatedAt,
                        ExpiresAt = booking.ExpiresAt ?? booking.CreatedAt.AddMinutes(_options.HoldDurationMinutes),
                        ReleasedAt = now,
                        Status = "Expired",
                        ReleaseReason = "Holding time exceeded without payment",
                        CreatedAt = now
                    };
                    await _context.SeatHoldAttempts.AddAsync(attempt, cancellationToken);
                }
            }
            else
            {
                // Idempotency: if already Expired, do not recount or re-evaluate
                if (attempt.Status == "Expired")
                {
                    return;
                }

                attempt.Status = "Expired";
                attempt.ReleasedAt = now;
                attempt.ReleaseReason = "Holding time exceeded without payment";
                _context.SeatHoldAttempts.Update(attempt);
            }

            if (attempt != null)
            {
                await _context.SaveChangesAsync(cancellationToken);

                // Count expired holds in the sliding tracking window (e.g. 30 minutes UTC)
                var windowStart = now.AddMinutes(-_options.TrackingWindowMinutes);
                var expiredCount = await _context.SeatHoldAttempts
                    .CountAsync(a => a.UserId == attempt.UserId &&
                                     a.Status == "Expired" &&
                                     (a.ReleasedAt ?? a.ExpiresAt) >= windowStart, cancellationToken);

                _logger.LogInformation("User {UserId} has {ExpiredCount} expired holds in sliding window of {Window}m",
                    attempt.UserId, expiredCount, _options.TrackingWindowMinutes);

                // If threshold reached (e.g. 3 times), impose temporary restriction (15 minutes)
                if (expiredCount >= _options.MaxExpiredHolds)
                {
                    var hasActiveRestriction = await _context.SeatHoldRestrictions
                        .AnyAsync(r => r.UserId == attempt.UserId && r.Status == "Active" && r.RestrictedUntil > now, cancellationToken);

                    if (!hasActiveRestriction)
                    {
                        var restriction = new SeatHoldRestriction
                        {
                            UserId = attempt.UserId,
                            RestrictionType = "TemporaryHoldLimit",
                            Reason = $"Hết hạn giữ ghế {expiredCount} lần trong {_options.TrackingWindowMinutes} phút.",
                            ViolationCount = expiredCount,
                            RestrictedAt = now,
                            RestrictedUntil = now.AddMinutes(_options.RestrictionDurationMinutes),
                            Status = "Active",
                            CreatedAt = now
                        };

                        await _context.SeatHoldRestrictions.AddAsync(restriction, cancellationToken);
                        await _context.SaveChangesAsync(cancellationToken);

                        _logger.LogWarning("Applied seat hold restriction for User {UserId}: {ViolationCount} expired holds in window. Restricted until {Until} UTC",
                            attempt.UserId, expiredCount, restriction.RestrictedUntil);
                    }
                }
            }
        }

        public async Task RecordHoldCompletedAsync(
            int bookingId,
            CancellationToken cancellationToken = default)
        {
            var attempt = await _context.SeatHoldAttempts
                .FirstOrDefaultAsync(a => a.BookingId == bookingId, cancellationToken);

            if (attempt != null)
            {
                var wasExpired = attempt.Status == "Expired";
                attempt.Status = "Completed";
                attempt.ReleasedAt = null;
                attempt.ReleaseReason = "Payment completed successfully";
                _context.SeatHoldAttempts.Update(attempt);
                await _context.SaveChangesAsync(cancellationToken);

                // If it was previously marked expired (e.g. webhook arrived late for valid payment),
                // check if we should remove or lift any active restriction for this user
                if (wasExpired)
                {
                    var windowStart = DateTime.UtcNow.AddMinutes(-_options.TrackingWindowMinutes);
                    var remainingExpiredCount = await _context.SeatHoldAttempts
                        .CountAsync(a => a.Id != attempt.Id &&
                                         a.UserId == attempt.UserId &&
                                         a.Status == "Expired" &&
                                         (a.ReleasedAt ?? a.ExpiresAt) >= windowStart, cancellationToken);

                    if (remainingExpiredCount < _options.MaxExpiredHolds)
                    {
                        var activeRestrictions = await _context.SeatHoldRestrictions
                            .Where(r => r.UserId == attempt.UserId && r.Status == "Active")
                            .ToListAsync(cancellationToken);

                        foreach (var r in activeRestrictions)
                        {
                            r.Status = "Lifted";
                            r.UpdatedAt = DateTime.UtcNow;
                            _logger.LogInformation("Lifted seat hold restriction {Id} for User {UserId} because late payment confirmed legitimate transaction.", r.Id, attempt.UserId);
                        }

                        if (activeRestrictions.Any())
                        {
                            await _context.SaveChangesAsync(cancellationToken);
                        }
                    }
                }
            }
        }

        public async Task RecordHoldCancelledAsync(
            int bookingId,
            CancellationToken cancellationToken = default)
        {
            var attempt = await _context.SeatHoldAttempts
                .FirstOrDefaultAsync(a => a.BookingId == bookingId, cancellationToken);

            if (attempt != null && attempt.Status == "Active")
            {
                var now = DateTime.UtcNow;
                // If attempt already expired or is within 5 seconds of expiration, record as expired instead of cancelled
                if (attempt.ExpiresAt <= now.AddSeconds(5))
                {
                    await RecordHoldExpiredAsync(bookingId, cancellationToken);
                    return;
                }

                attempt.Status = "Cancelled";
                attempt.ReleasedAt = now;
                attempt.ReleaseReason = "Customer cancelled booking";
                _context.SeatHoldAttempts.Update(attempt);
                await _context.SaveChangesAsync(cancellationToken);
            }
        }

        public async Task<SeatHoldRestrictionResult> GetRestrictionAsync(
            int userId,
            CancellationToken cancellationToken = default)
        {
            var now = DateTime.UtcNow;
            var restriction = await _context.SeatHoldRestrictions
                .Where(r => r.UserId == userId && r.Status == "Active")
                .OrderByDescending(r => r.RestrictedUntil)
                .FirstOrDefaultAsync(cancellationToken);

            if (restriction == null)
            {
                return new SeatHoldRestrictionResult { IsRestricted = false };
            }

            if (restriction.RestrictedUntil <= now.AddMilliseconds(500))
            {
                restriction.Status = "Expired";
                restriction.UpdatedAt = now;
                await _context.SaveChangesAsync(cancellationToken);
                return new SeatHoldRestrictionResult { IsRestricted = false };
            }

            var remainingSeconds = (int)Math.Max(0, Math.Ceiling((restriction.RestrictedUntil - now).TotalSeconds));
            if (remainingSeconds <= 0)
            {
                restriction.Status = "Expired";
                restriction.UpdatedAt = now;
                await _context.SaveChangesAsync(cancellationToken);
                return new SeatHoldRestrictionResult { IsRestricted = false };
            }
            return new SeatHoldRestrictionResult
            {
                IsRestricted = true,
                RestrictionType = restriction.RestrictionType,
                Reason = restriction.Reason,
                ViolationCount = restriction.ViolationCount,
                RestrictedAt = restriction.RestrictedAt,
                RestrictedUntil = restriction.RestrictedUntil,
                RemainingSeconds = remainingSeconds
            };
        }

        private static List<int> ParseSeatIds(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<int>();
            return raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(s => int.TryParse(s.Trim(), out var id) ? id : (int?)null)
                      .Where(id => id.HasValue)
                      .Select(id => id!.Value)
                      .ToList();
        }
    }
}
