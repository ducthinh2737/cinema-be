using System;
using System.Collections.Generic;

namespace CinemaBooking.API.Domain.Exceptions
{
    /// <summary>
    /// Represents errors that occur due to business rules violations.
    /// Maps to BadRequest (400) in Global Exception Middleware.
    /// </summary>
    public class BusinessException : InvalidOperationException
    {
        public BusinessException(string message) : base(message) { }
    }

    /// <summary>
    /// Represents errors that occur when a resource is not found.
    /// Maps to NotFound (404) in Global Exception Middleware.
    /// </summary>
    public class NotFoundException : KeyNotFoundException
    {
        public NotFoundException(string message) : base(message) { }
    }

    /// <summary>
    /// Represents errors that occur during data validation.
    /// Maps to BadRequest (400) in Global Exception Middleware.
    /// </summary>
    public class ValidationException : ArgumentException
    {
        public ValidationException(string message) : base(message) { }
    }

    /// <summary>
    /// Represents errors that occur due to invalid requests.
    /// Maps to BadRequest (400) in Global Exception Middleware.
    /// </summary>
    public class BadRequestException : Exception
    {
        public BadRequestException(string message) : base(message) { }
    }

    /// <summary>
    /// Represents errors triggered by the Anti Seat Holding Abuse policy
    /// (e.g. SEAT_HOLD_LIMIT_EXCEEDED, ACTIVE_BOOKING_EXISTS, SEAT_HOLD_RESTRICTED, SAME_SEAT_COOLDOWN).
    /// </summary>
    public class SeatHoldPolicyException : BusinessException
    {
        public string ErrorCode { get; }
        public DateTime? RestrictedUntil { get; }
        public int? RetryAfterSeconds { get; }
        public int? PendingBookingId { get; }
        public string? PendingBookingCode { get; }

        public SeatHoldPolicyException(
            string errorCode,
            string message,
            DateTime? restrictedUntil = null,
            int? retryAfterSeconds = null,
            int? pendingBookingId = null,
            string? pendingBookingCode = null)
            : base(message)
        {
            ErrorCode = errorCode;
            RestrictedUntil = restrictedUntil;
            RetryAfterSeconds = retryAfterSeconds;
            PendingBookingId = pendingBookingId;
            PendingBookingCode = pendingBookingCode;
        }
    }
}
