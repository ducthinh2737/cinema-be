using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CinemaBooking.API.Middleware
{
    public class ExceptionMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionMiddleware> _logger;
        private readonly IHostEnvironment _env;

        public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger, IHostEnvironment env)
        {
            _next = next;
            _logger = logger;
            _env = env;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An unhandled exception occurred during request execution. TraceId: {TraceId}", context.TraceIdentifier);
                await HandleExceptionAsync(context, ex);
            }
        }

        private async Task HandleExceptionAsync(HttpContext context, Exception exception)
        {
            context.Response.ContentType = "application/json";

            var statusCode = exception switch
            {
                CinemaBooking.API.Domain.Exceptions.ValidationException => HttpStatusCode.BadRequest,
                CinemaBooking.API.Domain.Exceptions.BusinessException => HttpStatusCode.BadRequest,
                CinemaBooking.API.Domain.Exceptions.NotFoundException => HttpStatusCode.NotFound,
                ArgumentException => HttpStatusCode.BadRequest,
                InvalidOperationException => HttpStatusCode.BadRequest,
                KeyNotFoundException => HttpStatusCode.NotFound,
                UnauthorizedAccessException => HttpStatusCode.Unauthorized,
                _ => HttpStatusCode.InternalServerError
            };

            context.Response.StatusCode = (int)statusCode;

            var correlationId = context.Request.Headers["X-Correlation-ID"].ToString();
            if (string.IsNullOrEmpty(correlationId))
            {
                correlationId = context.TraceIdentifier;
            }

            string? errorCode = null;
            DateTime? restrictedUntil = null;
            int? retryAfterSeconds = null;
            int? pendingBookingId = null;
            string? pendingBookingCode = null;

            if (exception is CinemaBooking.API.Domain.Exceptions.SeatHoldPolicyException policyEx)
            {
                errorCode = policyEx.ErrorCode;
                restrictedUntil = policyEx.RestrictedUntil;
                retryAfterSeconds = policyEx.RetryAfterSeconds;
                pendingBookingId = policyEx.PendingBookingId;
                pendingBookingCode = policyEx.PendingBookingCode;
            }

            var response = new ErrorResponse
            {
                StatusCode = context.Response.StatusCode,
                Message = exception.Message,
                ErrorCode = errorCode,
                RestrictedUntil = restrictedUntil,
                RetryAfterSeconds = retryAfterSeconds,
                PendingBookingId = pendingBookingId,
                PendingBookingCode = pendingBookingCode,
                Details = _env.IsDevelopment() ? exception.ToString() : "An unexpected error occurred. Please contact administrator.",
                TraceId = context.TraceIdentifier,
                CorrelationId = correlationId
            };

            var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            var json = JsonSerializer.Serialize(response, options);

            await context.Response.WriteAsync(json);
        }
    }

    public class ErrorResponse
    {
        public int StatusCode { get; set; }
        public string Message { get; set; } = null!;
        public string? ErrorCode { get; set; }
        public DateTime? RestrictedUntil { get; set; }
        public int? RetryAfterSeconds { get; set; }
        public int? PendingBookingId { get; set; }
        public string? PendingBookingCode { get; set; }
        public string? Details { get; set; }
        public string TraceId { get; set; } = null!;
        public string CorrelationId { get; set; } = null!;
    }
}
