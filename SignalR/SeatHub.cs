using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using CinemaBooking.API.Models.SeatHoldPolicy;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.SignalR
{
    public class SeatHubResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<int> SeatIds { get; set; } = new();
        public DateTime? ExpiredAt { get; set; }
        public int RemainingSeconds { get; set; }
        public Dictionary<int, string>? LockTokens { get; set; }
        public long LockVersion { get; set; }
    }

    public class SeatHub : Hub
    {
        private readonly ISeatLockService _seatLockService;
        private readonly ISeatHoldPolicyService _seatHoldPolicyService;
        private readonly SeatHoldPolicyOptions _seatHoldOptions;

        public SeatHub(
            ISeatLockService seatLockService,
            ISeatHoldPolicyService seatHoldPolicyService,
            IOptions<SeatHoldPolicyOptions> seatHoldOptions)
        {
            _seatLockService = seatLockService;
            _seatHoldPolicyService = seatHoldPolicyService;
            _seatHoldOptions = seatHoldOptions?.Value ?? new SeatHoldPolicyOptions();
        }

        private string ResolveUserId(string clientUserId)
        {
            var authUserId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                          ?? Context.User?.FindFirst("sub")?.Value
                          ?? Context.User?.FindFirst("userId")?.Value;

            if (!string.IsNullOrEmpty(authUserId))
            {
                return authUserId;
            }

            // Security: Never trust client-supplied userId for unauthenticated connections!
            return string.Empty;
        }

        public async Task JoinShowtime(int showtimeId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"Showtime_{showtimeId}");
        }

        public async Task LeaveShowtime(int showtimeId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"Showtime_{showtimeId}");
        }

        public async Task<SeatHubResponse> SelectSeats(int showtimeId, List<int> seatIds, string userId, string sessionId)
        {
            if (seatIds == null || !seatIds.Any())
            {
                return new SeatHubResponse { Success = false, Message = "Danh sách ghế trống." };
            }

            const int MaxSeatsAllowed = 8;
            if (seatIds.Distinct().Count() > MaxSeatsAllowed)
            {
                return new SeatHubResponse
                {
                    Success = false,
                    Message = $"Bạn chỉ được giữ tối đa {MaxSeatsAllowed} ghế cho mỗi lần đặt vé.",
                    SeatIds = seatIds
                };
            }

            var effectiveUserId = ResolveUserId(userId);
            if (int.TryParse(effectiveUserId, out int parsedUserId) && parsedUserId > 0)
            {
                var restriction = await _seatHoldPolicyService.GetRestrictionAsync(parsedUserId, Context.ConnectionAborted);
                if (restriction.IsRestricted)
                {
                    return new SeatHubResponse
                    {
                        Success = false,
                        Message = restriction.Reason ?? "Tài khoản của bạn đang bị tạm ngừng giữ ghế mới do có nhiều đơn hết hạn.",
                        SeatIds = seatIds
                    };
                }
            }

            int holdMinutes = _seatHoldOptions.HoldDurationMinutes > 0 ? _seatHoldOptions.HoldDurationMinutes : 10;
            var locked = await _seatLockService.LockMultipleSeatsAsync(showtimeId, seatIds, effectiveUserId, sessionId, holdMinutes, Context.ConnectionAborted);
            if (locked != null && locked.Success)
            {
                return new SeatHubResponse
                {
                    Success = true,
                    Message = "Giữ ghế thành công.",
                    SeatIds = locked.LockedSeats,
                    ExpiredAt = locked.ExpiredAt,
                    RemainingSeconds = locked.RemainingSeconds,
                    LockTokens = locked.LockTokens,
                    LockVersion = locked.LockVersion
                };
            }
            else
            {
                return new SeatHubResponse
                {
                    Success = false,
                    Message = locked?.Message ?? "Một hoặc nhiều ghế đã bị khóa bởi người khác.",
                    SeatIds = locked?.FailedSeats ?? seatIds
                };
            }
        }

        public Task<SeatHubResponse> SelectSeat(int showtimeId, int seatId, string userId, string sessionId)
        {
            return SelectSeats(showtimeId, new List<int> { seatId }, userId, sessionId);
        }

        public async Task<SeatHubResponse> ReleaseSeats(int showtimeId, List<int> seatIds, string userId, string sessionId, string? lockToken = null)
        {
            if (seatIds == null || !seatIds.Any())
            {
                return new SeatHubResponse { Success = true, Message = "Danh sách ghế trống." };
            }

            var effectiveUserId = ResolveUserId(userId);
            var tokensDict = new Dictionary<int, string>();
            if (!string.IsNullOrEmpty(lockToken))
            {
                var trimmed = lockToken.Trim();
                if (trimmed.StartsWith("{") && trimmed.EndsWith("}"))
                {
                    try
                    {
                        var parsed = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(trimmed);
                        if (parsed != null)
                        {
                            foreach (var kvp in parsed)
                            {
                                if (int.TryParse(kvp.Key, out int sId) && !string.IsNullOrEmpty(kvp.Value))
                                {
                                    tokensDict[sId] = kvp.Value;
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Fallback to single token interpretation if not a valid JSON dictionary
                    }
                }

                if (!tokensDict.Any())
                {
                    if (seatIds.Count == 1)
                    {
                        tokensDict[seatIds[0]] = lockToken;
                    }
                    // For multiple seats with a single string token, do NOT assign to all seats
                    // to prevent false tokenMismatch rejections (each seat has its own distinct token).
                }
            }

            // force: false strictly enforced for client hub calls
            var unlocked = await _seatLockService.UnlockMultipleSeatsAsync(showtimeId, seatIds, effectiveUserId, sessionId, force: false, lockTokens: tokensDict, cancellationToken: Context.ConnectionAborted);
            if (unlocked != null && unlocked.Success)
            {
                return new SeatHubResponse
                {
                    Success = true,
                    Message = "Mở khóa ghế thành công.",
                    SeatIds = unlocked.LockedSeats,
                    LockVersion = unlocked.LockVersion
                };
            }
            else
            {
                return new SeatHubResponse
                {
                    Success = false,
                    Message = unlocked?.Message ?? "Không thể mở khóa ghế.",
                    SeatIds = unlocked?.FailedSeats ?? seatIds
                };
            }
        }

        public Task<SeatHubResponse> ReleaseSeat(int showtimeId, int seatId, string userId, string sessionId, string? lockToken = null)
        {
            return ReleaseSeats(showtimeId, new List<int> { seatId }, userId, sessionId, lockToken);
        }

        /// <summary>
        /// Clients cannot call ConfirmBooking directly; confirmations originate internally from backend after payment.
        /// </summary>
        public Task ConfirmBooking(int showtimeId, List<int> seatIds)
        {
            throw new HubException("Thao tác này chỉ dành cho hệ thống backend xử lý thanh toán.");
        }

        public async Task<SeatHubResponse> RefreshSeatLock(int showtimeId, List<int> seatIds, string userId, string sessionId)
        {
            var effectiveUserId = ResolveUserId(userId);
            int holdMinutes = _seatHoldOptions.HoldDurationMinutes > 0 ? _seatHoldOptions.HoldDurationMinutes : 10;
            var refreshed = await _seatLockService.RefreshSeatLockAsync(showtimeId, seatIds, effectiveUserId, sessionId, holdMinutes, Context.ConnectionAborted);
            if (refreshed != null && refreshed.Success)
            {
                return new SeatHubResponse 
                { 
                    Success = true, 
                    Message = "Seat locks refreshed successfully.", 
                    SeatIds = seatIds,
                    ExpiredAt = refreshed.ExpiredAt,
                    RemainingSeconds = refreshed.RemainingSeconds,
                    LockVersion = refreshed.LockVersion
                };
            }
            else
            {
                return new SeatHubResponse 
                { 
                    Success = false, 
                    Message = refreshed?.Message ?? "Failed to refresh seat locks.", 
                    SeatIds = seatIds 
                };
            }
        }
    }
}
