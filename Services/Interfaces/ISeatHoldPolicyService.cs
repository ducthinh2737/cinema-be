using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CinemaBooking.API.Models.Bookings;

namespace CinemaBooking.API.Services.Interfaces
{
    public class SeatHoldValidationResult
    {
        public bool IsAllowed { get; set; }
        public string? ErrorCode { get; set; }
        public string? Message { get; set; }
        public DateTime? RestrictedUntil { get; set; }
        public int? RetryAfterSeconds { get; set; }
        public int? ActiveBookingId { get; set; }
        public string? ActiveBookingCode { get; set; }

        public static SeatHoldValidationResult Allowed() => new() { IsAllowed = true };

        public static SeatHoldValidationResult Denied(
            string errorCode,
            string message,
            DateTime? restrictedUntil = null,
            int? retryAfterSeconds = null,
            int? activeBookingId = null,
            string? activeBookingCode = null) =>
            new()
            {
                IsAllowed = false,
                ErrorCode = errorCode,
                Message = message,
                RestrictedUntil = restrictedUntil,
                RetryAfterSeconds = retryAfterSeconds,
                ActiveBookingId = activeBookingId,
                ActiveBookingCode = activeBookingCode
            };
    }

    public class SeatHoldRestrictionResult
    {
        public bool IsRestricted { get; set; }
        public string? RestrictionType { get; set; }
        public string? Reason { get; set; }
        public int ViolationCount { get; set; }
        public DateTime? RestrictedAt { get; set; }
        public DateTime? RestrictedUntil { get; set; }
        public int? RemainingSeconds { get; set; }
    }

    /// <summary>
    /// Service dedicated to enforcing the Anti Seat Holding Abuse policy:
    /// - Max seats per booking (8)
    /// - Single active hold per user
    /// - Threshold of expired holds in a 30-minute sliding window (3 times -> 15 min ban)
    /// - Same-seat cooldown after expiration (5 min)
    /// </summary>
    public interface ISeatHoldPolicyService
    {
        Task<SeatHoldValidationResult> ValidateHoldRequestAsync(
            int userId,
            int showtimeId,
            IReadOnlyCollection<int> seatIds,
            CancellationToken cancellationToken = default);

        Task<SeatHoldAttempt> RecordHoldCreatedAsync(
            int userId,
            int bookingId,
            int showtimeId,
            IReadOnlyCollection<int> seatIds,
            DateTime startedAt,
            DateTime expiresAt,
            CancellationToken cancellationToken = default);

        Task RecordHoldExpiredAsync(
            int bookingId,
            CancellationToken cancellationToken = default);

        Task RecordHoldCompletedAsync(
            int bookingId,
            CancellationToken cancellationToken = default);

        Task RecordHoldCancelledAsync(
            int bookingId,
            CancellationToken cancellationToken = default);

        Task<SeatHoldRestrictionResult> GetRestrictionAsync(
            int userId,
            CancellationToken cancellationToken = default);
    }
}
