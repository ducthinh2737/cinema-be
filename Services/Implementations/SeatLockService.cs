using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using CinemaBooking.API.Data;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.SignalR;

namespace CinemaBooking.API.Services.Implementations
{
    /// <summary>
    /// Production-grade enterprise realtime Seat Locking Service utilizing Redis Lua scripts
    /// with Redis Cluster hash tag compatibility ({seatlock:showtime:{id}}), Redis Set index tracking,
    /// atomic all-or-nothing multi-seat locking, safe transitions, couple seat pairing,
    /// strict 10-minute hold cap, and thread-safe distributed cache fallback.
    /// </summary>
    public class SeatLockService : ISeatLockService
    {
        private readonly IDistributedCache _cache;
        private readonly IMemoryCache _memoryCache;
        private readonly IHubContext<SeatHub> _hubContext;
        private readonly ILogger<SeatLockService> _logger;
        private readonly IConnectionMultiplexer? _redisConnection;
        private readonly IDatabase? _redisDb;
        private readonly IServiceProvider? _serviceProvider;
        private readonly bool _isRedisConfigured;

        public SeatLockService(
            IDistributedCache cache,
            IMemoryCache memoryCache,
            IHubContext<SeatHub> hubContext,
            ILogger<SeatLockService> logger,
            IConnectionMultiplexer? redisConnection = null,
            IServiceProvider? serviceProvider = null)
        {
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
            _hubContext = hubContext ?? throw new ArgumentNullException(nameof(hubContext));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _redisConnection = redisConnection;
            _serviceProvider = serviceProvider;

            if (_redisConnection != null)
            {
                _isRedisConfigured = true;
                try
                {
                    _redisDb = _redisConnection.GetDatabase();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to retrieve Redis database. Operating in Fail-Closed mode (Memory Fallback will NOT be used).");
                    _redisDb = null;
                }
            }
        }

        #region Cache Key Strategies (Redis Cluster Hash Tag Safe)

        // Using {seatlock:showtime:{showtimeId}} hash tag ensures all keys for the showtime map to the same Redis Cluster slot!
        private string GetSeatKey(int showtimeId, int seatId) => $"{{seatlock:showtime:{showtimeId}}}:seat:{seatId}";
        private string GetShowtimeAllSeatsKey(int showtimeId) => $"{{seatlock:showtime:{showtimeId}}}:all_seats";
        private string GetSessionKey(int showtimeId, string? sessionId, string? userId)
        {
            var id = !string.IsNullOrEmpty(sessionId) ? $"session:{sessionId}" : (!string.IsNullOrEmpty(userId) ? $"user:{userId}" : "anonymous");
            return $"{{seatlock:showtime:{showtimeId}}}:{id}";
        }

        private static DateTime ParseUtc(string dateStr)
        {
            return DateTime.Parse(dateStr, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        }

        #endregion

        #region Lua Scripts for Redis Atomic Operations

        /// <summary>
        /// Atomic Lua script for locking multiple seats:
        /// KEYS[1]: index key -> {seatlock:showtime:{showtimeId}}:all_seats
        /// KEYS[2]: session key -> {seatlock:showtime:{showtimeId}}:session:{sessionId}
        /// KEYS[3]: version key -> {seatlock:showtime:{showtimeId}}:version
        /// KEYS[4..N+3]: seat keys -> {seatlock:showtime:{showtimeId}}:seat:{seatId}
        /// ARGV[1]: showtimeId (number)
        /// ARGV[2]: userId (string)
        /// ARGV[3]: sessionId (string)
        /// ARGV[4]: maxHoldSeconds (number, capped at 600)
        /// ARGV[5]: nowIso (ISO string)
        /// ARGV[6]: seatIdsJson (JSON array of numbers)
        /// ARGV[7]: lockTokensJson (JSON array of strings)
        /// ARGV[8]: defaultExpiredAtIso (ISO string)
        /// </summary>
        private const string AtomicMultiLockLua = @"
local indexKey = KEYS[1]
local sessionKey = KEYS[2]
local versionKey = KEYS[3]
local showtimeId = tonumber(ARGV[1])
local userId = ARGV[2]
local sessionId = ARGV[3]
local maxHoldSeconds = tonumber(ARGV[4])
local nowIso = ARGV[5]
local seatIds = cjson.decode(ARGV[6])
local lockTokens = cjson.decode(ARGV[7])
local defaultExpiredAtIso = ARGV[8]

-- Helper: Format ISO 8601 UTC timestamp directly from epoch ms (ensures 100% sync with Redis TIME)
local function formatIsoUtc(ms)
    local sec = math.floor(ms / 1000)
    local millis = math.floor(ms % 1000)
    local d = math.floor(sec / 86400)
    local remSec = sec % 86400
    local hour = math.floor(remSec / 3600)
    local remHour = remSec % 3600
    local min = math.floor(remHour / 60)
    local s = remHour % 60

    local l = d + 68569 + 2440588
    local n = math.floor((4 * l) / 146097)
    l = l - math.floor((146097 * n + 3) / 4)
    local i = math.floor((4000 * (l + 1)) / 1461001)
    l = l - math.floor((1461 * i) / 4) + 31
    local j = math.floor((80 * l) / 2447)
    local day = l - math.floor((2447 * j) / 80)
    l = math.floor(j / 11)
    local month = j + 2 - (12 * l)
    local year = 100 * (n - 49) + i + l

    return string.format('%04d-%02d-%02dT%02d:%02d:%02d.%03dZ', year, month, day, hour, min, s, millis)
end

-- 1. Redis Server Time (millisecond precision to eliminate clock drift)
local rTime = redis.call('TIME')
local nowMs = (tonumber(rTime[1]) * 1000) + math.floor(tonumber(rTime[2]) / 1000)
local maxHoldMs = math.min(maxHoldSeconds, 600) * 1000

-- 2. Inspect session hold window and active session seats (Strict 10-minute cap & max 8 cumulative seats)
local sessionLockedAtMs = nowMs
local sessionExpiresAtMs = nowMs + maxHoldMs
local sessionLockedAt = formatIsoUtc(sessionLockedAtMs)
local sessionExpiredAt = formatIsoUtc(sessionExpiresAtMs)
local activeSessionSeatsMap = {}
local currentActiveCount = 0

local sessionRaw = redis.call('get', sessionKey)
if sessionRaw then
    local sessionData = cjson.decode(sessionRaw)
    if sessionData.Seats and type(sessionData.Seats) == 'table' then
        for _, sId in ipairs(sessionData.Seats) do
            local sKey = '{seatlock:showtime:' .. tostring(showtimeId) .. '}:seat:' .. tostring(sId)
            local sRaw = redis.call('get', sKey)
            if sRaw then
                local pttl = redis.call('pttl', sKey)
                if pttl > 0 then
                    local sData = cjson.decode(sRaw)
                    local owns = false
                    if sData.SessionId and sData.SessionId ~= '' and sData.UserId and sData.UserId ~= '' then
                        owns = (sessionId ~= '' and sData.SessionId == sessionId) and (userId ~= '' and sData.UserId == userId)
                    elseif sData.SessionId and sData.SessionId ~= '' then
                        owns = (sessionId ~= '' and sData.SessionId == sessionId)
                    elseif sData.UserId and sData.UserId ~= '' then
                        owns = (userId ~= '' and sData.UserId == userId)
                    end
                    if owns and not activeSessionSeatsMap[tostring(sId)] then
                        activeSessionSeatsMap[tostring(sId)] = true
                        currentActiveCount = currentActiveCount + 1
                    end
                end
            end
        end
    end

    if currentActiveCount > 0 then
        local sExpMs = tonumber(sessionData.ExpiresAtMs)
        if sExpMs then
            if sExpMs <= nowMs then
                return cjson.encode({
                    success = false,
                    code = 'SESSION_EXPIRED',
                    message = 'Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.',
                    failedSeats = seatIds
                })
            else
                sessionExpiresAtMs = sExpMs
                sessionLockedAtMs = tonumber(sessionData.LockedAtMs) or (sessionExpiresAtMs - maxHoldMs)

                -- Enforce strict 10-minute hard cap from sessionLockedAtMs: no self-extension allowed
                local hardCapMs = sessionLockedAtMs + (600 * 1000)
                if sessionExpiresAtMs > hardCapMs then
                    sessionExpiresAtMs = hardCapMs
                end

                -- Point 1: Block lock creation if session has expired after TTL calculation
                if sessionExpiresAtMs <= nowMs then
                    return cjson.encode({
                        success = false,
                        code = 'SESSION_EXPIRED',
                        message = 'Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.',
                        failedSeats = seatIds
                    })
                end

                sessionExpiredAt = formatIsoUtc(sessionExpiresAtMs)
                sessionLockedAt = formatIsoUtc(sessionLockedAtMs)
            end
        elseif sessionData.Status == 'Expired' then
            return cjson.encode({
                success = false,
                code = 'SESSION_EXPIRED',
                message = 'Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.',
                failedSeats = seatIds
            })
        end
    else
        -- When currentActiveCount == 0, the user currently holds NO seats.
        -- Starting selection again grants a fresh 10-minute hold window!
        sessionLockedAtMs = nowMs
        sessionExpiresAtMs = nowMs + maxHoldMs
        sessionLockedAt = formatIsoUtc(sessionLockedAtMs)
        sessionExpiredAt = formatIsoUtc(sessionExpiresAtMs)
    end
end

-- Validate cumulative 8 seats limit for the session
local projectedNewCount = 0
for i = 1, #seatIds do
    local sIdStr = tostring(seatIds[i])
    if not activeSessionSeatsMap[sIdStr] then
        projectedNewCount = projectedNewCount + 1
    end
end

if (currentActiveCount + projectedNewCount) > 8 then
    return cjson.encode({
        success = false,
        code = 'EXCEEDS_MAX_SEATS',
        message = 'Bạn chỉ được giữ tối đa 8 ghế trong một phiên đặt vé.',
        activeCount = currentActiveCount,
        projectedCount = (currentActiveCount + projectedNewCount)
    })
end

-- 3. Phase 1: Validation Phase (All-or-Nothing check)
local existingSeats = {}
local failedSeats = {}
local existingCount = 0

for i = 1, #seatIds do
    local seatKey = KEYS[i + 3]
    local seatId = seatIds[i]
    local raw = redis.call('get', seatKey)
    if raw then
        local pttl = redis.call('pttl', seatKey)
        if pttl <= 0 then
            existingSeats[tostring(seatId)] = nil
        else
            local data = cjson.decode(raw)
            if data.HoldType == 'PendingBooking' or data.HoldType == 'Booked' then
                table.insert(failedSeats, seatId)
            else
                local isMine = false
                if data.SessionId and data.SessionId ~= '' and data.UserId and data.UserId ~= '' then
                    isMine = (sessionId ~= '' and data.SessionId == sessionId) and (userId ~= '' and data.UserId == userId)
                elseif data.SessionId and data.SessionId ~= '' then
                    if sessionId ~= '' and data.SessionId == sessionId then
                        isMine = true
                    end
                elseif data.UserId and data.UserId ~= '' then
                    if userId ~= '' and data.UserId == userId then
                        isMine = true
                    end
                end

                if isMine then
                    existingSeats[tostring(seatId)] = data
                    existingCount = existingCount + 1
                    local seatExpMs = tonumber(data.ExpiresAtMs)
                    if seatExpMs and seatExpMs > nowMs and seatExpMs < sessionExpiresAtMs then
                        sessionExpiresAtMs = seatExpMs
                        sessionLockedAtMs = tonumber(data.LockedAtMs) or (sessionExpiresAtMs - maxHoldMs)
                        sessionExpiredAt = formatIsoUtc(sessionExpiresAtMs)
                        sessionLockedAt = formatIsoUtc(sessionLockedAtMs)
                    end
                else
                    table.insert(failedSeats, seatId)
                end
            end
        end
    end
end

if #failedSeats > 0 then
    return cjson.encode({
        success = false,
        code = 'SEAT_ALREADY_LOCKED',
        failedSeats = failedSeats
    })
end

-- Point 1: Block lock creation if session has expired after all TTL calculation steps
if sessionExpiresAtMs <= nowMs then
    return cjson.encode({
        success = false,
        code = 'SESSION_EXPIRED',
        message = 'Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.',
        failedSeats = seatIds
    })
end

local isRetry = (existingCount == #seatIds)

-- 4. Phase 2: Acquisition & Commit Phase (All seats valid)
local lockedSeats = {}
local resultTokens = {}
local remainingSecs = math.max(1, math.floor((sessionExpiresAtMs - nowMs) / 1000))

local opLockVersion = 0
if isRetry then
    local firstExisting = existingSeats[tostring(seatIds[1])]
    if firstExisting and firstExisting.LockVersion then
        opLockVersion = tonumber(firstExisting.LockVersion) or 0
    else
        opLockVersion = tonumber(redis.call('get', versionKey)) or 0
    end
else
    opLockVersion = redis.call('incr', versionKey)
    redis.call('expire', versionKey, 86400)
end

for i = 1, #seatIds do
    local seatKey = KEYS[i + 3]
    local seatId = seatIds[i]
    local existing = existingSeats[tostring(seatId)]

    if existing then
        if userId ~= '' and (not existing.UserId or existing.UserId == '') then
            existing.UserId = userId
        end
        if sessionId ~= '' and (not existing.SessionId or existing.SessionId == '') then
            existing.SessionId = sessionId
        end
        if not isRetry then
            existing.LockVersion = opLockVersion
            local expMs = tonumber(existing.ExpiresAtMs) or sessionExpiresAtMs
            existing.ExpiredAt = formatIsoUtc(expMs)
            redis.call('set', seatKey, cjson.encode(existing), 'PXAT', expMs)
        end
        table.insert(lockedSeats, seatId)
        resultTokens[tostring(seatId)] = existing.LockToken or lockTokens[i]
        activeSessionSeatsMap[tostring(seatId)] = true
    else
        local token = lockTokens[i]
        local seatData = {
            ShowtimeId = showtimeId,
            SeatId = seatId,
            UserId = userId,
            SessionId = sessionId,
            LockToken = token,
            LockVersion = opLockVersion,
            HoldType = 'TemporarySelection',
            BookingId = cjson.null,
            LockedAt = sessionLockedAt,
            ExpiredAt = sessionExpiredAt,
            ExpiresAtMs = sessionExpiresAtMs,
            LockedAtMs = sessionLockedAtMs
        }
        redis.call('set', seatKey, cjson.encode(seatData), 'PXAT', sessionExpiresAtMs)
        redis.call('sadd', indexKey, seatId)
        table.insert(lockedSeats, seatId)
        resultTokens[tostring(seatId)] = token
        activeSessionSeatsMap[tostring(seatId)] = true
    end
end

local updatedSessionSeats = {}
for sIdStr, _ in pairs(activeSessionSeatsMap) do
    table.insert(updatedSessionSeats, tonumber(sIdStr))
end

local sessionPayload = {
    LockedAt = sessionLockedAt,
    ExpiredAt = sessionExpiredAt,
    ExpiresAtMs = sessionExpiresAtMs,
    LockedAtMs = sessionLockedAtMs,
    Seats = updatedSessionSeats,
    Status = 'Active'
}
-- Keep session record for 24 hours to prevent session resurrection after expiration
redis.call('set', sessionKey, cjson.encode(sessionPayload))
redis.call('expire', sessionKey, 86400)
redis.call('expire', indexKey, 86400)

return cjson.encode({
    success = true,
    isRetry = isRetry,
    lockedSeats = lockedSeats,
    expiredAt = sessionExpiredAt,
    expiresAtMs = sessionExpiresAtMs,
    remainingSeconds = remainingSecs,
    lockTokens = resultTokens,
    lockVersion = opLockVersion
})";

        /// <summary>
        /// Atomic Lua script for transitioning locks to PendingBooking:
        /// KEYS[1]: version key -> {seatlock:showtime:{showtimeId}}:version
        /// KEYS[2..N+1]: seat keys -> {seatlock:showtime:{showtimeId}}:seat:{seatId}
        /// ARGV[1]: showtimeId
        /// ARGV[2]: userId
        /// ARGV[3]: sessionId
        /// ARGV[4]: bookingId
        /// ARGV[5]: seatIdsJson
        /// </summary>
        private const string AtomicTransitionToBookingLua = @"
local versionKey = KEYS[1]
local showtimeId = tonumber(ARGV[1])
local userId = ARGV[2]
local sessionId = ARGV[3]
local bookingId = tonumber(ARGV[4])
local seatIds = cjson.decode(ARGV[5])

local rTime = redis.call('TIME')
local nowMs = (tonumber(rTime[1]) * 1000) + math.floor(tonumber(rTime[2]) / 1000)

local seatDataList = {}
for i = 1, #seatIds do
    local seatKey = KEYS[i + 1]
    local seatId = seatIds[i]
    local raw = redis.call('get', seatKey)
    if not raw then
        return cjson.encode({ success = false, code = 'SEAT_NOT_LOCKED', failedSeat = seatId, message = 'Ghế chưa được giữ hoặc đã hết hạn.' })
    end

    local pttl = redis.call('pttl', seatKey)
    if pttl <= 0 then
        return cjson.encode({ success = false, code = 'SEAT_EXPIRED', failedSeat = seatId, message = 'Thời gian giữ ghế đã hết hạn.' })
    end

    local data = cjson.decode(raw)
    local expMs = tonumber(data.ExpiresAtMs)
    if expMs and expMs <= nowMs then
        return cjson.encode({ success = false, code = 'SEAT_EXPIRED', failedSeat = seatId, message = 'Thời gian giữ ghế đã hết hạn.' })
    end
    local isMine = false
    if data.SessionId and data.SessionId ~= '' and data.UserId and data.UserId ~= '' then
        isMine = (sessionId ~= '' and data.SessionId == sessionId) and (userId ~= '' and data.UserId == userId)
    elseif data.SessionId and data.SessionId ~= '' then
        if sessionId ~= '' and data.SessionId == sessionId then
            isMine = true
        end
    elseif data.UserId and data.UserId ~= '' then
        if userId ~= '' and data.UserId == userId then
            isMine = true
        end
    end

    if not isMine then
        return cjson.encode({ success = false, code = 'UNAUTHORIZED', failedSeat = seatId, message = 'Bạn không sở hữu khóa giữ ghế này.' })
    end

    if tonumber(data.ShowtimeId) ~= showtimeId then
        return cjson.encode({ success = false, code = 'SHOWTIME_MISMATCH', failedSeat = seatId, message = 'Suất chiếu không khớp.' })
    end

    if data.HoldType == 'Booked' or (data.HoldType == 'PendingBooking' and data.BookingId and tonumber(data.BookingId) ~= bookingId) then
        return cjson.encode({ success = false, code = 'ALREADY_BOOKED', failedSeat = seatId, message = 'Ghế đã thuộc về một đơn đặt vé khác.' })
    end

    table.insert(seatDataList, { key = seatKey, data = data, pttl = pttl, seatId = seatId })
end

-- All seats valid: commit transition atomically
local opLockVersion = redis.call('incr', versionKey)
redis.call('expire', versionKey, 86400)

local transitionedSeats = {}
local earliestExpiredAt = nil
local minPttl = 999999999

for i = 1, #seatDataList do
    local item = seatDataList[i]
    local data = item.data
    data.HoldType = 'PendingBooking'
    data.BookingId = bookingId
    data.LockVersion = opLockVersion
    if userId ~= '' then
        data.UserId = userId
    end
    -- Keep LockedAt, ExpiredAt, LockToken intact! Zero TTL extension!
    local expMs = tonumber(data.ExpiresAtMs)
    if expMs then
        redis.call('set', item.key, cjson.encode(data), 'PXAT', expMs)
    else
        redis.call('set', item.key, cjson.encode(data), 'PX', item.pttl)
    end
    table.insert(transitionedSeats, item.seatId)

    if item.pttl < minPttl then
        minPttl = item.pttl
        earliestExpiredAt = data.ExpiredAt
    end
end

return cjson.encode({
    success = true,
    transitionedSeats = transitionedSeats,
    expiredAt = earliestExpiredAt,
    remainingSeconds = math.max(0, math.floor(minPttl / 1000)),
    lockVersion = opLockVersion
})";

        /// <summary>
        /// Atomic Lua script for reverting PendingBooking seats back to TemporarySelection hold:
        /// KEYS[1]: version key -> {seatlock:showtime:{showtimeId}}:version
        /// KEYS[2]: session key -> {seatlock:showtime:{showtimeId}}:session:{sessionId}
        /// KEYS[3..N+2]: seat keys -> {seatlock:showtime:{showtimeId}}:seat:{seatId}
        /// ARGV[1]: showtimeId (number)
        /// ARGV[2]: userId (string)
        /// ARGV[3]: sessionId (string)
        /// ARGV[4]: bookingId (number)
        /// ARGV[5]: seatIdsJson (JSON array of numbers)
        /// </summary>
        private const string AtomicRevertBookingToHoldLua = @"
local versionKey = KEYS[1]
local sessionKey = KEYS[2]
local showtimeId = tonumber(ARGV[1])
local userId = ARGV[2]
local sessionId = ARGV[3]
local bookingId = tonumber(ARGV[4])
local seatIds = cjson.decode(ARGV[5])

local rTime = redis.call('TIME')
local nowMs = (tonumber(rTime[1]) * 1000) + math.floor(tonumber(rTime[2]) / 1000)

local seatDataList = {}
for i = 1, #seatIds do
    local seatKey = KEYS[i + 2]
    local seatId = seatIds[i]
    local raw = redis.call('get', seatKey)
    if raw then
        local pttl = redis.call('pttl', seatKey)
        if pttl > 0 then
            local ok, data = pcall(cjson.decode, raw)
            if ok and data then
                local expMs = tonumber(data.ExpiresAtMs)
                if not expMs or expMs > nowMs then
                    local matchBooking = data.BookingId and tonumber(data.BookingId) == bookingId
                    local matchSession = sessionId ~= '' and data.SessionId and data.SessionId == sessionId
                    local matchUser = userId ~= '' and data.UserId and data.UserId == userId

                    if matchBooking or matchSession or matchUser then
                        table.insert(seatDataList, { key = seatKey, data = data, pttl = pttl, seatId = seatId })
                    end
                end
            end
        end
    end
end

if #seatDataList == 0 then
    return cjson.encode({
        success = true,
        revertedSeats = {},
        remainingSeconds = 0,
        lockVersion = tonumber(redis.call('get', versionKey)) or 0
    })
end

local opLockVersion = redis.call('incr', versionKey)
redis.call('expire', versionKey, 86400)

local revertedSeats = {}
local earliestExpiredAt = nil
local minPttl = 999999999

for i = 1, #seatDataList do
    local item = seatDataList[i]
    local data = item.data
    data.HoldType = 'TemporarySelection'
    data.BookingId = cjson.null
    data.LockVersion = opLockVersion
    if sessionId ~= '' then
        data.SessionId = sessionId
    end
    if userId ~= '' then
        data.UserId = userId
    end

    local expMs = tonumber(data.ExpiresAtMs)
    if expMs then
        redis.call('set', item.key, cjson.encode(data), 'PXAT', expMs)
    else
        redis.call('set', item.key, cjson.encode(data), 'PX', item.pttl)
    end
    table.insert(revertedSeats, item.seatId)

    if item.pttl < minPttl then
        minPttl = item.pttl
        earliestExpiredAt = data.ExpiredAt
    end
end

local sessionRaw = redis.call('get', sessionKey)
local sessionData = {}
if sessionRaw then
    local sok, sdecoded = pcall(cjson.decode, sessionRaw)
    if sok and sdecoded and type(sdecoded) == 'table' then
        sessionData = sdecoded
    end
end
local seatMap = {}
if sessionData.Seats and type(sessionData.Seats) == 'table' then
    for _, sid in ipairs(sessionData.Seats) do seatMap[sid] = true end
end
for _, sid in ipairs(revertedSeats) do seatMap[sid] = true end
local newSeats = {}
for sid, _ in pairs(seatMap) do table.insert(newSeats, sid) end
sessionData.Seats = newSeats
sessionData.ShowtimeId = showtimeId
if userId ~= '' then sessionData.UserId = userId end
if sessionId ~= '' then sessionData.SessionId = sessionId end
redis.call('set', sessionKey, cjson.encode(sessionData), 'EX', 86400)

return cjson.encode({
    success = true,
    revertedSeats = revertedSeats,
    expiredAt = earliestExpiredAt,
    remainingSeconds = math.max(0, math.floor(minPttl / 1000)),
    lockVersion = opLockVersion
})";

        /// <summary>
        /// Atomic 2-Phase Lua script for unlocking multiple seats:
        /// Phase 1: Validates that all seats can be unlocked (All-or-Nothing check).
        /// Phase 2: Deletes keys only if Phase 1 has zero failures.
        /// KEYS[1]: index key -> {seatlock:showtime:{showtimeId}}:all_seats
        /// KEYS[2]: session key -> {seatlock:showtime:{showtimeId}}:session:{sessionId}
        /// KEYS[3]: version key -> {seatlock:showtime:{showtimeId}}:version
        /// KEYS[4..N+3]: seat keys -> {seatlock:showtime:{showtimeId}}:seat:{seatId}
        /// ARGV[1]: force ("1" or "0")
        /// ARGV[2]: userId
        /// ARGV[3]: sessionId
        /// ARGV[4]: seatIdsJson
        /// ARGV[5]: lockTokensJson (Dictionary<string, string>)
        /// </summary>
        private const string AtomicMultiUnlockLua = @"
local indexKey = KEYS[1]
local sessionKey = KEYS[2]
local versionKey = KEYS[3]
local force = ARGV[1] == '1'
local userId = ARGV[2]
local sessionId = ARGV[3]
local seatIds = cjson.decode(ARGV[4])
local lockTokens = cjson.decode(ARGV[5])

local failedSeats = {}
local unauthorizedSeats = {}
local pendingBookingSeats = {}
local validSeatsToUnlock = {}
local notFoundSeats = {}

-- Phase 1: Validation Phase (All-or-Nothing check)
for i = 1, #seatIds do
    local seatKey = KEYS[i + 3]
    local seatId = seatIds[i]
    local raw = redis.call('get', seatKey)
    if not raw then
        table.insert(notFoundSeats, seatId)
    else
        local data = cjson.decode(raw)
        
        -- STRICT RULE: PendingBooking and Booked locks can NEVER be unlocked via AtomicMultiUnlockLua!
        if data.HoldType == 'PendingBooking' or data.HoldType == 'Booked' then
            table.insert(pendingBookingSeats, seatId)
            table.insert(failedSeats, seatId)
        else
            local token = lockTokens[tostring(seatId)]
            local tokenMismatch = false
            if token and token ~= '' then
                if not data.LockToken or data.LockToken ~= token then
                    tokenMismatch = true
                end
            end

            local isOwner = false
            if tokenMismatch then
                isOwner = false
            elseif token and token ~= '' and data.LockToken and data.LockToken == token then
                isOwner = true
            elseif data.SessionId and data.SessionId ~= '' and data.UserId and data.UserId ~= '' then
                isOwner = (sessionId ~= '' and data.SessionId == sessionId) and (userId ~= '' and data.UserId == userId)
            elseif data.SessionId and data.SessionId ~= '' then
                if sessionId ~= '' and data.SessionId == sessionId then
                    isOwner = true
                end
            elseif data.UserId and data.UserId ~= '' then
                if userId ~= '' and data.UserId == userId then
                    isOwner = true
                end
            end

            if isOwner then
                table.insert(validSeatsToUnlock, { key = seatKey, seatId = seatId })
            else
                table.insert(unauthorizedSeats, seatId)
                table.insert(failedSeats, seatId)
            end
        end
    end
end

-- If ANY seat failed validation, abort completely! Zero keys deleted!
if #failedSeats > 0 then
    local errCode = 'VALIDATION_FAILED'
    if #pendingBookingSeats > 0 then
        errCode = 'PENDING_BOOKING_PROTECTED'
    elseif #unauthorizedSeats > 0 then
        errCode = 'UNAUTHORIZED'
    end

    return cjson.encode({
        success = false,
        code = errCode,
        unlockedSeats = {},
        failedSeats = failedSeats,
        notFoundSeats = notFoundSeats,
        unauthorizedSeats = unauthorizedSeats,
        pendingBookingSeats = pendingBookingSeats
    })
end

-- Phase 2: Execution Phase (All validated, commit unlock)
local unlockedSeats = {}
for i = 1, #validSeatsToUnlock do
    local item = validSeatsToUnlock[i]
    redis.call('del', item.key)
    redis.call('srem', indexKey, item.seatId)
    table.insert(unlockedSeats, item.seatId)
end

-- Clean not-found seats from index set
for i = 1, #notFoundSeats do
    redis.call('srem', indexKey, notFoundSeats[i])
end

-- Update session tracking to remove unlocked seats
local sessionRaw = redis.call('get', sessionKey)
if sessionRaw then
    local sessionData = cjson.decode(sessionRaw)
    if sessionData.Seats and type(sessionData.Seats) == 'table' then
        local unmap = {}
        for _, sId in ipairs(unlockedSeats) do
            unmap[sId] = true
        end
        for _, sId in ipairs(notFoundSeats) do
            unmap[sId] = true
        end
        local newSeats = {}
        for _, sId in ipairs(sessionData.Seats) do
            if not unmap[sId] then
                table.insert(newSeats, sId)
            end
        end
        sessionData.Seats = newSeats
        if #newSeats == 0 then
            redis.call('del', sessionKey)
        else
            redis.call('set', sessionKey, cjson.encode(sessionData))
            redis.call('expire', sessionKey, 86400)
        end
    end
end

-- Increment monotonic versionKey if seats were unlocked
local opLockVersion = 0
if #unlockedSeats > 0 then
    opLockVersion = redis.call('incr', versionKey)
    redis.call('expire', versionKey, 86400)
else
    opLockVersion = tonumber(redis.call('get', versionKey)) or 0
end

return cjson.encode({
    success = true,
    code = 'OK',
    unlockedSeats = unlockedSeats,
    failedSeats = {},
    notFoundSeats = notFoundSeats,
    unauthorizedSeats = {},
    pendingBookingSeats = {},
    lockVersion = opLockVersion
})";

        /// <summary>
        /// Atomic 2-Phase Lua script specifically designed for releasing PendingBooking locks.
        /// Verifies BookingId, ShowtimeId, and HoldType == 'PendingBooking' for every seat.
        /// Guaranteed All-or-Nothing: if ANY seat belongs to another booking/user or differs in showtime,
        /// aborts completely without deleting any keys, preventing lock theft and double booking.
        /// KEYS[1]: index key -> {seatlock:showtime:{showtimeId}}:all_seats
        /// KEYS[2]: version key -> {seatlock:showtime:{showtimeId}}:version
        /// KEYS[3..N+2]: seat keys -> {seatlock:showtime:{showtimeId}}:seat:{seatId}
        /// ARGV[1]: bookingId (number)
        /// ARGV[2]: showtimeId (number)
        /// ARGV[3]: seatIdsJson (JSON array of numbers)
        /// </summary>
        private const string AtomicUnlockBookingSeatsLua = @"
local indexKey = KEYS[1]
local versionKey = KEYS[2]
local bookingId = tonumber(ARGV[1])
local showtimeId = tonumber(ARGV[2])
local seatIds = cjson.decode(ARGV[3])

local toUnlock = {}
local alreadyAbsent = {}
local ownershipMismatch = {}

-- Phase 1: Validation Phase (All-or-Nothing check)
for i = 1, #seatIds do
    local seatKey = KEYS[i + 2]
    local seatId = seatIds[i]
    local raw = redis.call('get', seatKey)

    if not raw then
        table.insert(alreadyAbsent, seatId)
    else
        local ok, data = pcall(cjson.decode, raw)
        if not ok or not data then
            -- Corrupted or unparseable JSON: treat as mismatch to prevent blind deletion
            table.insert(ownershipMismatch, seatId)
        else
            local pttl = redis.call('pttl', seatKey)
            if pttl <= 0 then
                -- Expired key not yet swept by Redis
                table.insert(alreadyAbsent, seatId)
            else
                local matchBooking = data.BookingId and tonumber(data.BookingId) == bookingId
                local matchShowtime = data.ShowtimeId and tonumber(data.ShowtimeId) == showtimeId
                local matchHoldType = data.HoldType and data.HoldType == 'PendingBooking'

                if matchBooking and matchShowtime and matchHoldType then
                    table.insert(toUnlock, {
                        key = seatKey,
                        seatId = seatId,
                        sessionId = data.SessionId or '',
                        userId = data.UserId or ''
                    })
                else
                    table.insert(ownershipMismatch, seatId)
                end
            end
        end
    end
end

-- If ANY seat has ownership mismatch, do NOT delete any key!
if #ownershipMismatch > 0 then
    return cjson.encode({
        success = false,
        code = 'OWNERSHIP_MISMATCH',
        message = 'Một hoặc nhiều ghế không thuộc về đơn hàng này hoặc đã bị chiếm giữ bởi phiên khác.',
        unlockedSeats = {},
        alreadyAbsent = alreadyAbsent,
        failedSeats = ownershipMismatch,
        lockVersion = tonumber(redis.call('get', versionKey)) or 0
    })
end

-- Phase 2: Execution Phase (All validated, commit deletions)
local unlockedSeats = {}
local sessionsToUpdate = {}

for i = 1, #toUnlock do
    local item = toUnlock[i]
    redis.call('del', item.key)
    redis.call('srem', indexKey, item.seatId)
    table.insert(unlockedSeats, item.seatId)

    local sKey = nil
    if item.sessionId and item.sessionId ~= '' then
        sKey = '{seatlock:showtime:' .. tostring(showtimeId) .. '}:session:' .. item.sessionId
    elseif item.userId and item.userId ~= '' then
        sKey = '{seatlock:showtime:' .. tostring(showtimeId) .. '}:user:' .. item.userId
    end

    if sKey then
        if not sessionsToUpdate[sKey] then
            sessionsToUpdate[sKey] = {}
        end
        sessionsToUpdate[sKey][item.seatId] = true
    end
end

-- Clean already-absent seats from index set
for i = 1, #alreadyAbsent do
    redis.call('srem', indexKey, alreadyAbsent[i])
end

-- Update session tracking for affected sessions only
for sKey, removedSeatsMap in pairs(sessionsToUpdate) do
    local sRaw = redis.call('get', sKey)
    if sRaw then
        local sData = cjson.decode(sRaw)
        if sData.Seats and type(sData.Seats) == 'table' then
            local newSeats = {}
            for _, sId in ipairs(sData.Seats) do
                if not removedSeatsMap[sId] then
                    table.insert(newSeats, sId)
                end
            end
            sData.Seats = newSeats
            redis.call('set', sKey, cjson.encode(sData))
            redis.call('expire', sKey, 86400)
        end
    end
end

local opLockVersion = 0
if #unlockedSeats > 0 then
    opLockVersion = redis.call('incr', versionKey)
    redis.call('expire', versionKey, 86400)
else
    opLockVersion = tonumber(redis.call('get', versionKey)) or 0
end

return cjson.encode({
    success = true,
    code = 'OK',
    unlockedSeats = unlockedSeats,
    alreadyAbsent = alreadyAbsent,
    failedSeats = {},
    lockVersion = opLockVersion
})";

        /// <summary>
        /// Atomic Lua script for sweeping expired seat locks safely.
        /// Ensures no newly acquired lock is mistakenly deleted.
        /// KEYS[1]: index key -> {seatlock:showtime:{showtimeId}}:all_seats
        /// KEYS[2]: version key -> {seatlock:showtime:{showtimeId}}:version
        /// ARGV[1]: prefix -> {seatlock:showtime:{showtimeId}}
        /// </summary>
        private const string AtomicCleanupExpiredSeatsLua = @"
local indexKey = KEYS[1]
local versionKey = KEYS[2]
local prefix = ARGV[1]

-- 1. Redis Server Time (millisecond precision to eliminate clock skew)
local rTime = redis.call('TIME')
local nowMs = (tonumber(rTime[1]) * 1000) + math.floor(tonumber(rTime[2]) / 1000)

local members = redis.call('smembers', indexKey)
local expiredSeats = {}

for i = 1, #members do
    local seatId = members[i]
    local seatKey = prefix .. ':seat:' .. seatId
    local raw = redis.call('get', seatKey)
    if not raw then
        redis.call('srem', indexKey, seatId)
        table.insert(expiredSeats, tonumber(seatId))
    else
        local ok, data = pcall(cjson.decode, raw)
        if ok and data then
            local expMs = tonumber(data.ExpiresAtMs)
            local pttl = redis.call('pttl', seatKey)

            local isExpired = false
            if pttl == -2 then
                isExpired = true
            elseif pttl > 0 then
                if expMs and expMs <= nowMs then
                    isExpired = true
                end
            elseif pttl == 0 then
                isExpired = true
            end

            if isExpired then
                redis.call('del', seatKey)
                redis.call('srem', indexKey, seatId)
                table.insert(expiredSeats, tonumber(seatId))
            end
        else
            local pttl = redis.call('pttl', seatKey)
            if pttl <= 0 and pttl ~= -1 then
                redis.call('del', seatKey)
                redis.call('srem', indexKey, seatId)
                table.insert(expiredSeats, tonumber(seatId))
            end
        end
    end
end

local sweepVersion = 0
if #expiredSeats > 0 then
    sweepVersion = redis.call('incr', versionKey)
    redis.call('expire', versionKey, 86400)
else
    sweepVersion = tonumber(redis.call('get', versionKey)) or 0
end

return cjson.encode({
    expiredSeats = expiredSeats,
    lockVersion = sweepVersion
})";

        #endregion

        #region Showtime Concurrency Synchronization (Memory Fallback)

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> _showtimeLocks = new();

        private SemaphoreSlim GetShowtimeLock(int showtimeId)
        {
            return _showtimeLocks.GetOrAdd(showtimeId, _ => new SemaphoreSlim(1, 1));
        }

        #endregion

        #region Showtime Layout and Couple Seat Discovery

        private class ShowtimeLayoutCacheItem
        {
            public int HallId { get; set; }
            public HashSet<int> ValidSeatIds { get; set; } = new();
            public Dictionary<int, int> CouplePartners { get; set; } = new();
        }

        /// <summary>
        /// Retrieves the showtime seat layout including all valid active seats in the hall and couple seat pair mappings.
        /// Caches lookup for 5 minutes. Fails closed if DbContext cannot resolve layout or showtime does not exist.
        /// </summary>
        private Task<(bool Success, HashSet<int> ValidSeatIds, Dictionary<int, int> CouplePartners)> GetShowtimeSeatLayoutAsync(int showtimeId, CancellationToken cancellationToken = default)
        {
            return GetShowtimeSeatLayoutAsync(showtimeId, forceRefresh: false, cancellationToken);
        }

        /// <summary>
        /// Retrieves the showtime seat layout including all valid active seats in the hall and couple seat pair mappings.
        /// Caches lookup for 5 minutes. Fails closed if DbContext cannot resolve layout or showtime does not exist.
        /// Supports force refresh to reload layout from DB when room configuration changes.
        /// </summary>
        private async Task<(bool Success, HashSet<int> ValidSeatIds, Dictionary<int, int> CouplePartners)> GetShowtimeSeatLayoutAsync(int showtimeId, bool forceRefresh, CancellationToken cancellationToken = default)
        {
            var cacheKey = $"showtime_seat_layout:{showtimeId}";
            if (!forceRefresh && _memoryCache.TryGetValue(cacheKey, out ShowtimeLayoutCacheItem? cached) && cached != null)
            {
                return (true, cached.ValidSeatIds, cached.CouplePartners);
            }

            if (_serviceProvider == null)
            {
                _logger.LogWarning("ServiceProvider is null. Cannot query seat layout for Showtime {ShowtimeId}. Failing closed.", showtimeId);
                return (false, new HashSet<int>(), new Dictionary<int, int>());
            }

            try
            {
                using var scope = _serviceProvider.CreateScope();
                var dbContext = scope.ServiceProvider.GetService<CinemaDbContext>();
                if (dbContext == null)
                {
                    _logger.LogWarning("CinemaDbContext unavailable. Cannot verify seats for Showtime {ShowtimeId}. Failing closed.", showtimeId);
                    return (false, new HashSet<int>(), new Dictionary<int, int>());
                }

                var showtime = await dbContext.Showtimes
                    .AsNoTracking()
                    .Include(s => s.Hall)
                    .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId, cancellationToken);
                if (showtime == null || showtime.IsDeleted || (showtime.Hall != null && showtime.Hall.IsDeleted) ||
                    string.Equals(showtime.Status, "Cancelled", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(showtime.Status, "Inactive", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("Showtime {ShowtimeId} not found, deleted, inactive, or belongs to a deleted hall. Failing closed for seat layout verification.", showtimeId);
                    return (false, new HashSet<int>(), new Dictionary<int, int>());
                }

                var allHallSeats = await dbContext.Seats
                    .AsNoTracking()
                    .Include(s => s.SeatType)
                    .Where(s => s.HallId == showtime.HallId && !s.IsDeleted && (s.SeatType == null || !s.SeatType.IsDeleted))
                    .ToListAsync(cancellationToken);

                if (allHallSeats.Count == 0)
                {
                    _logger.LogWarning("Hall {HallId} for Showtime {ShowtimeId} has no active seats. Failing closed for seat layout verification.", showtime.HallId, showtimeId);
                    return (false, new HashSet<int>(), new Dictionary<int, int>());
                }

                var validSeatIds = allHallSeats.Select(s => s.SeatId).ToHashSet();

                var coupleSeats = allHallSeats
                    .Where(s => s.SeatType != null &&
                                (PricingService.IsCoupleSeat(s.SeatType.TypeName) ||
                                 (!string.IsNullOrWhiteSpace(s.SeatType.Description) &&
                                  (s.SeatType.Description.Contains("đôi", StringComparison.OrdinalIgnoreCase) ||
                                   s.SeatType.Description.Contains("couple", StringComparison.OrdinalIgnoreCase)))))
                    .ToList();

                var pairs = new Dictionary<int, int>();
                var rowGroups = coupleSeats.GroupBy(s => s.SeatCode.Length > 0 ? s.SeatCode.Substring(0, 1) : "A");

                foreach (var group in rowGroups)
                {
                    var sortedSeats = group
                        .Select(s =>
                        {
                            int num = 0;
                            if (s.SeatCode.Length > 1) int.TryParse(s.SeatCode.Substring(1), out num);
                            return new { s.SeatId, Number = num };
                        })
                        .OrderBy(s => s.Number)
                        .ToList();

                    for (int i = 0; i < sortedSeats.Count - 1; i += 2)
                    {
                        var seatA = sortedSeats[i];
                        var seatB = sortedSeats[i + 1];
                        if (seatB.Number == seatA.Number + 1)
                        {
                            pairs[seatA.SeatId] = seatB.SeatId;
                            pairs[seatB.SeatId] = seatA.SeatId;
                        }
                        else
                        {
                            _logger.LogWarning("Couple seats in row are not adjacent: Seat {SeatA} (Number {NumA}) and Seat {SeatB} (Number {NumB})",
                                seatA.SeatId, seatA.Number, seatB.SeatId, seatB.Number);
                        }
                    }
                }

                var item = new ShowtimeLayoutCacheItem
                {
                    HallId = showtime.HallId,
                    ValidSeatIds = validSeatIds,
                    CouplePartners = pairs
                };

                _memoryCache.Set(cacheKey, item, TimeSpan.FromMinutes(5));
                _memoryCache.Set($"couple_partners:showtime:{showtimeId}", pairs, TimeSpan.FromMinutes(5));
                return (true, validSeatIds, pairs);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to resolve seat layout for Showtime {ShowtimeId}. Fail-closed mode active.", showtimeId);
                return (false, new HashSet<int>(), new Dictionary<int, int>());
            }
        }

        /// <summary>
        /// Explicitly invalidates the cached room seat layout and couple seat pairs for a showtime.
        /// Useful when theater administrators update seats, seat types, or hall configurations.
        /// </summary>
        public void InvalidateSeatLayoutCache(int showtimeId)
        {
            _memoryCache.Remove($"showtime_seat_layout:{showtimeId}");
            _memoryCache.Remove($"couple_partners:showtime:{showtimeId}");
        }

        /// <summary>
        /// Retrieves couple seat pair mappings for a showtime. Caches lookup for 5 minutes.
        /// Fails closed if DbContext cannot resolve layout or showtime does not exist.
        /// </summary>
        private Task<(bool Success, Dictionary<int, int> Pairs)> GetCouplePartnersAsync(int showtimeId, CancellationToken cancellationToken = default)
        {
            return GetCouplePartnersAsync(showtimeId, forceRefresh: false, cancellationToken);
        }

        /// <summary>
        /// Retrieves couple seat pair mappings for a showtime with optional force refresh.
        /// Fails closed if DbContext cannot resolve layout or showtime does not exist.
        /// </summary>
        private async Task<(bool Success, Dictionary<int, int> Pairs)> GetCouplePartnersAsync(int showtimeId, bool forceRefresh, CancellationToken cancellationToken = default)
        {
            var (success, _, pairs) = await GetShowtimeSeatLayoutAsync(showtimeId, forceRefresh, cancellationToken);
            return (success, pairs);
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Locks a single seat by delegating to atomic multi-seat lock. Automatically pairs couple seats.
        /// </summary>
        public async Task<SeatLockResult> LockSeatAsync(int showtimeId, int seatId, string userId, string sessionId, int minutes = 10, CancellationToken cancellationToken = default)
        {
            var (layoutOk, validSeatIds, couplePartners) = await GetShowtimeSeatLayoutAsync(showtimeId, forceRefresh: false, cancellationToken);
            if (!layoutOk)
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = "Không thể xác thực cấu hình sơ đồ ghế. Vui lòng thử lại sau giây lát."
                };
            }

            if (!validSeatIds.Contains(seatId))
            {
                // Auto-refresh layout cache on miss: room configuration may have changed in DB
                var (refreshedOk, refreshedSeatIds, refreshedPartners) = await GetShowtimeSeatLayoutAsync(showtimeId, forceRefresh: true, cancellationToken);
                if (refreshedOk)
                {
                    validSeatIds = refreshedSeatIds;
                    couplePartners = refreshedPartners;
                }
            }

            if (!validSeatIds.Contains(seatId))
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = $"Ghế {seatId} không thuộc phòng chiếu của suất chiếu này hoặc không tồn tại.",
                    FailedSeats = new List<int> { seatId }
                };
            }

            var seatsToLock = new List<int> { seatId };
            if (couplePartners.TryGetValue(seatId, out int partnerId) && !seatsToLock.Contains(partnerId))
            {
                seatsToLock.Add(partnerId);
            }

            return await LockMultipleSeatsAsync(showtimeId, seatsToLock, userId, sessionId, minutes, cancellationToken);
        }

        /// <summary>
        /// Atomically locks multiple seats via Redis Lua script.
        /// Guaranteed all-or-nothing: if any seat is taken, no locks are acquired.
        /// Preserves initial 10-minute hold timestamp on re-entry and new seats within session.
        /// </summary>
        public async Task<SeatLockResult> LockMultipleSeatsAsync(int showtimeId, List<int> seatIds, string userId, string sessionId, int minutes = 10, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Locking multiple seats [{Seats}] for Showtime {ShowtimeId}, User {UserId}, Session {SessionId}",
                seatIds != null ? string.Join(",", seatIds) : "null", showtimeId, userId, sessionId);

            if (showtimeId <= 0 || seatIds == null || !seatIds.Any())
            {
                return new SeatLockResult { Success = false, Message = "Yêu cầu không hợp lệ. Suất chiếu hoặc danh sách ghế không đúng." };
            }

            var distinctSeatIds = seatIds.Distinct().ToList();
            if (distinctSeatIds.Any(id => id <= 0))
            {
                return new SeatLockResult { Success = false, Message = "Mã ghế không hợp lệ." };
            }

            const int MaxSeatsAllowed = 8;
            if (distinctSeatIds.Count > MaxSeatsAllowed)
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = $"Bạn chỉ được giữ tối đa {MaxSeatsAllowed} ghế cho mỗi lần đặt vé."
                };
            }

            if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(sessionId))
            {
                return new SeatLockResult { Success = false, Message = "Thiếu thông tin người dùng hoặc phiên đặt vé." };
            }

            // 1. P0: Validate all seats belong to the correct hall & showtime before locking
            var (layoutOk, validSeatIds, couplePartners) = await GetShowtimeSeatLayoutAsync(showtimeId, forceRefresh: false, cancellationToken);
            if (!layoutOk)
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = "Không thể xác thực cấu hình sơ đồ ghế. Vui lòng thử lại sau giây lát."
                };
            }

            var invalidSeats = distinctSeatIds.Where(id => !validSeatIds.Contains(id)).ToList();
            if (invalidSeats.Any())
            {
                // Auto-refresh layout cache on miss: room configuration may have recently changed in DB
                var (refreshedOk, refreshedSeatIds, refreshedPartners) = await GetShowtimeSeatLayoutAsync(showtimeId, forceRefresh: true, cancellationToken);
                if (refreshedOk)
                {
                    validSeatIds = refreshedSeatIds;
                    couplePartners = refreshedPartners;
                    invalidSeats = distinctSeatIds.Where(id => !validSeatIds.Contains(id)).ToList();
                }
            }

            if (invalidSeats.Any())
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = "Một hoặc nhiều ghế không thuộc về phòng chiếu của suất chiếu này hoặc không tồn tại.",
                    FailedSeats = invalidSeats
                };
            }

            // Validate Couple Seat rules: cannot select only half of a couple pair
            foreach (var seatId in distinctSeatIds)
            {
                if (couplePartners.TryGetValue(seatId, out int partnerId) && !distinctSeatIds.Contains(partnerId))
                {
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = $"Ghế {seatId} là ghế đôi và phải được chọn theo cả cặp cùng ghế {partnerId}.",
                        FailedSeats = new List<int> { seatId, partnerId }
                    };
                }
            }

            var holdSeconds = Math.Clamp(minutes, 1, 10) * 60;
            var now = DateTime.UtcNow;
            var nowIso = now.ToString("o");
            var defaultExpiredAt = now.AddSeconds(holdSeconds);
            var defaultExpiredAtIso = defaultExpiredAt.ToString("o");

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Fail-closed mode active.");
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giữ ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại sau giây lát."
                    };
                }

                var indexKey = (RedisKey)GetShowtimeAllSeatsKey(showtimeId);
                var sessionKey = (RedisKey)GetSessionKey(showtimeId, sessionId, userId);
                var versionKey = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";

                var keys = new List<RedisKey> { indexKey, sessionKey, versionKey };
                foreach (var id in distinctSeatIds)
                {
                    keys.Add((RedisKey)GetSeatKey(showtimeId, id));
                }

                var lockTokens = distinctSeatIds.Select(_ => Guid.NewGuid().ToString("N")).ToList();
                var seatIdsJson = JsonSerializer.Serialize(distinctSeatIds);
                var lockTokensJson = JsonSerializer.Serialize(lockTokens);

                var scriptArgs = new RedisValue[]
                {
                    showtimeId.ToString(),
                    userId ?? string.Empty,
                    sessionId ?? string.Empty,
                    holdSeconds.ToString(),
                    nowIso,
                    seatIdsJson,
                    lockTokensJson,
                    defaultExpiredAtIso
                };

                try
                {
                    var evalResult = await _redisDb.ScriptEvaluateAsync(AtomicMultiLockLua, keys.ToArray(), scriptArgs);
                    if (!evalResult.IsNull)
                    {
                        var jsonDoc = JsonDocument.Parse(evalResult.ToString());
                        var root = jsonDoc.RootElement;
                        bool success = root.GetProperty("success").GetBoolean();

                        if (success)
                        {
                            var lockedList = new List<int>();
                            foreach (var item in root.GetProperty("lockedSeats").EnumerateArray())
                            {
                                lockedList.Add(item.GetInt32());
                            }

                            DateTime expiredAt;
                            if (root.TryGetProperty("expiresAtMs", out var expMsProp) && expMsProp.GetInt64() > 0)
                            {
                                expiredAt = DateTimeOffset.FromUnixTimeMilliseconds(expMsProp.GetInt64()).UtcDateTime;
                            }
                            else
                            {
                                var expiredAtStr = root.GetProperty("expiredAt").GetString();
                                expiredAt = ParseUtc(expiredAtStr!);
                            }

                            var remainingSeconds = root.GetProperty("remainingSeconds").GetInt32();
                            long opLockVersion = root.TryGetProperty("lockVersion", out var lvProp) ? lvProp.GetInt64() : 0;

                            var resultTokens = new Dictionary<int, string>();
                            if (root.TryGetProperty("lockTokens", out var tokenProp))
                            {
                                foreach (var prop in tokenProp.EnumerateObject())
                                {
                                    if (int.TryParse(prop.Name, out int sId))
                                    {
                                        resultTokens[sId] = prop.Value.GetString() ?? string.Empty;
                                    }
                                }
                            }

                            bool isRetry = root.TryGetProperty("isRetry", out var rProp) && rProp.GetBoolean();
                            if (!isRetry)
                            {
                                // Broadcast bulk lock SignalR notification only when state changes (not on idempotent retry)
                                await NotifySeatsLockedBulkAsync(showtimeId, lockedList, userId ?? string.Empty, sessionId ?? string.Empty, opLockVersion, cancellationToken);
                            }

                            return new SeatLockResult
                            {
                                Success = true,
                                Message = "Giữ ghế thành công.",
                                LockedSeats = lockedList,
                                ExpiredAt = expiredAt,
                                RemainingSeconds = remainingSeconds,
                                LockTokens = resultTokens,
                                LockVersion = opLockVersion
                            };
                        }
                        else
                        {
                            var msg = root.TryGetProperty("message", out var mProp) ? mProp.GetString() : "Một hoặc nhiều ghế bạn chọn đã bị khóa bởi người dùng khác.";
                            var failedList = new List<int>();
                            if (root.TryGetProperty("failedSeats", out var failedProp))
                            {
                                foreach (var item in failedProp.EnumerateArray())
                                {
                                    failedList.Add(item.GetInt32());
                                }
                            }

                            return new SeatLockResult
                            {
                                Success = false,
                                Message = msg ?? "Không thể giữ ghế.",
                                FailedSeats = failedList
                            };
                        }
                    }

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không nhận được phản hồi từ dịch vụ giữ ghế."
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Redis execution failed for LockMultipleSeatsAsync on Showtime {ShowtimeId}. Fail-closed mode active.", showtimeId);
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giữ ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại sau giây lát."
                    };
                }
            }

            // Single-Instance Development Mode (Used ONLY when Redis is not configured: _redisConnection == null)
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var sessionKey = GetSessionKey(showtimeId, sessionId, userId);
                DateTime sessionExpiredAt = defaultExpiredAt;
                DateTime sessionLockedAt = now;
                var activeSessionSeats = new HashSet<int>();

                var existingSessionJson = await _cache.GetStringAsync(sessionKey, cancellationToken);
                if (existingSessionJson != null)
                {
                    try
                    {
                        var sDoc = JsonDocument.Parse(existingSessionJson).RootElement;
                        if (sDoc.TryGetProperty("Seats", out var seatsProp))
                        {
                            foreach (var sItem in seatsProp.EnumerateArray())
                            {
                                int sId = sItem.GetInt32();
                                var sInfo = await GetSeatLockInfoAsync(showtimeId, sId, cancellationToken);
                                if (sInfo != null && sInfo.ExpiredAt > now)
                                {
                                    bool owns = false;
                                    if (!string.IsNullOrEmpty(sInfo.UserId) && !string.IsNullOrEmpty(sInfo.SessionId))
                                    {
                                        owns = (!string.IsNullOrEmpty(userId) && sInfo.UserId == userId) &&
                                               (!string.IsNullOrEmpty(sessionId) && sInfo.SessionId == sessionId);
                                    }
                                    else if (!string.IsNullOrEmpty(sInfo.SessionId))
                                    {
                                        owns = (!string.IsNullOrEmpty(sessionId) && sInfo.SessionId == sessionId);
                                    }
                                    else if (!string.IsNullOrEmpty(sInfo.UserId))
                                    {
                                        owns = (!string.IsNullOrEmpty(userId) && sInfo.UserId == userId);
                                    }
                                    if (owns)
                                    {
                                        activeSessionSeats.Add(sId);
                                    }
                                }
                            }
                        }

                        if (activeSessionSeats.Count > 0)
                        {
                            var expStr = sDoc.GetProperty("ExpiredAt").GetString();
                            var exp = ParseUtc(expStr!);
                            if (exp <= now)
                            {
                                return new SeatLockResult
                                {
                                    Success = false,
                                    Message = "Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.",
                                    FailedSeats = distinctSeatIds
                                };
                            }

                            sessionExpiredAt = exp;
                            sessionLockedAt = ParseUtc(sDoc.GetProperty("LockedAt").GetString()!);


                        }
                        else
                        {
                            // User currently holds 0 active seats: fresh 10-minute hold window!
                            sessionLockedAt = now;
                            sessionExpiredAt = defaultExpiredAt;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to parse session data for session {SessionKey}", sessionKey);
                    }
                }

                // Enforce strict 10-minute hold cap from sessionLockedAt: no self-extension
                var maxAllowedExpiration = sessionLockedAt.AddMinutes(10);
                if (sessionExpiredAt > maxAllowedExpiration)
                {
                    sessionExpiredAt = maxAllowedExpiration;
                }

                // Point 1: Block lock creation if session has expired after TTL calculation
                if (sessionExpiredAt <= now)
                {
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.",
                        FailedSeats = distinctSeatIds
                    };
                }

                // Cumulative 8 seats limit check
                int projectedNewSeats = distinctSeatIds.Count(id => !activeSessionSeats.Contains(id));
                if (activeSessionSeats.Count + projectedNewSeats > MaxSeatsAllowed)
                {
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = $"Bạn chỉ được giữ tối đa {MaxSeatsAllowed} ghế trong một phiên đặt vé."
                    };
                }

                var existingLocks = new Dictionary<int, SeatLockInfo>();
                var failedSeats = new List<int>();

                foreach (var seatId in distinctSeatIds)
                {
                    var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                    if (lockInfo != null && lockInfo.ExpiredAt > now)
                    {
                        if (lockInfo.HoldType == "PendingBooking" || lockInfo.HoldType == "Booked")
                        {
                            failedSeats.Add(seatId);
                            continue;
                        }

                        bool isMine = false;
                        if (!string.IsNullOrEmpty(lockInfo.UserId) && !string.IsNullOrEmpty(lockInfo.SessionId))
                        {
                            isMine = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId) &&
                                     (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                        }
                        else if (!string.IsNullOrEmpty(lockInfo.SessionId))
                        {
                            isMine = (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                        }
                        else if (!string.IsNullOrEmpty(lockInfo.UserId))
                        {
                            isMine = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId);
                        }

                        if (!isMine)
                        {
                            failedSeats.Add(seatId);
                        }
                        else
                        {
                            existingLocks[seatId] = lockInfo;
                            if (lockInfo.ExpiredAt < sessionExpiredAt)
                            {
                                sessionExpiredAt = lockInfo.ExpiredAt;
                                sessionLockedAt = lockInfo.LockedAt;
                            }
                        }
                    }
                }

                if (failedSeats.Any())
                {
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Một hoặc nhiều ghế đã bị khóa bởi người dùng khác.",
                        FailedSeats = failedSeats
                    };
                }

                // Point 1: Block lock creation if session has expired after all TTL calculation steps
                if (sessionExpiredAt <= now)
                {
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Phiên đặt vé đã hết hạn giữ chỗ (10 phút). Vui lòng bắt đầu phiên mới.",
                        FailedSeats = distinctSeatIds
                    };
                }

                bool isMemRetry = (existingLocks.Count == distinctSeatIds.Count);
                var lockedSeats = new List<int>();
                var lockTokens = new Dictionary<int, string>();
                var remaining = (int)Math.Max(1, (sessionExpiredAt - now).TotalSeconds);

                long opLockVersion;
                if (isMemRetry)
                {
                    opLockVersion = existingLocks.Values.Select(x => x.LockVersion).DefaultIfEmpty(0).Max();
                }
                else
                {
                    opLockVersion = GenerateLockVersion();
                }

                // Snapshot pre-mutation state for Memory Fallback rollback
                var setKey = GetShowtimeAllSeatsKey(showtimeId);
                var originalSetIndexJson = await _cache.GetStringAsync(setKey, cancellationToken);
                var originalExistingSeatJsons = new Dictionary<string, string>();
                foreach (var kvp in existingLocks)
                {
                    var k = GetSeatKey(showtimeId, kvp.Key);
                    var oldJson = await _cache.GetStringAsync(k, cancellationToken);
                    if (oldJson != null)
                    {
                        originalExistingSeatJsons[k] = oldJson;
                    }
                }

                var newlyWrittenKeys = new List<string>();
                var newlyAddedSeats = new List<int>();

                try
                {
                    foreach (var seatId in distinctSeatIds)
                    {
                        var key = GetSeatKey(showtimeId, seatId);
                        if (existingLocks.TryGetValue(seatId, out var existing))
                        {
                            if (!isMemRetry)
                            {
                                existing.LockVersion = opLockVersion;
                                var json = JsonSerializer.Serialize(existing);
                                await _cache.SetStringAsync(key, json, new DistributedCacheEntryOptions { AbsoluteExpiration = existing.ExpiredAt }, cancellationToken);
                            }
                            lockTokens[seatId] = existing.LockToken;
                            lockedSeats.Add(seatId);
                            activeSessionSeats.Add(seatId);
                        }
                        else
                        {
                            var token = Guid.NewGuid().ToString("N");
                            var newInfo = new SeatLockInfo
                            {
                                ShowtimeId = showtimeId,
                                SeatId = seatId,
                                UserId = userId ?? string.Empty,
                                SessionId = sessionId ?? string.Empty,
                                LockToken = token,
                                LockVersion = opLockVersion,
                                HoldType = "TemporarySelection",
                                LockedAt = sessionLockedAt,
                                ExpiredAt = sessionExpiredAt,
                                ExpiresAtMs = new DateTimeOffset(sessionExpiredAt).ToUnixTimeMilliseconds(),
                                LockedAtMs = new DateTimeOffset(sessionLockedAt).ToUnixTimeMilliseconds()
                            };
                            var json = JsonSerializer.Serialize(newInfo);
                            newlyWrittenKeys.Add(key);
                            newlyAddedSeats.Add(seatId);
                            await _cache.SetStringAsync(key, json, new DistributedCacheEntryOptions { AbsoluteExpiration = sessionExpiredAt }, cancellationToken);
                            await AddSeatToSetIndexAsync(showtimeId, seatId, cancellationToken);

                            lockTokens[seatId] = token;
                            lockedSeats.Add(seatId);
                            activeSessionSeats.Add(seatId);
                        }
                    }

                    // Update session with 24 hours retention to prevent reuse after expiration
                    var sessPayload = JsonSerializer.Serialize(new
                    {
                        LockedAt = sessionLockedAt,
                        ExpiredAt = sessionExpiredAt,
                        ExpiresAtMs = new DateTimeOffset(sessionExpiredAt).ToUnixTimeMilliseconds(),
                        LockedAtMs = new DateTimeOffset(sessionLockedAt).ToUnixTimeMilliseconds(),
                        Seats = activeSessionSeats.ToList(),
                        Status = "Active"
                    });
                    await _cache.SetStringAsync(sessionKey, sessPayload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to commit seat locks to cache on Showtime {ShowtimeId}. Rolling back.", showtimeId);

                    // 1. Remove newly written keys and remove newly added seats from set index
                    foreach (var k in newlyWrittenKeys)
                    {
                        try { await _cache.RemoveAsync(k, CancellationToken.None); }
                        catch (Exception rbEx) { _logger.LogError(rbEx, "Rollback failed to remove seat key {Key} on Showtime {ShowtimeId}", k, showtimeId); }
                    }
                    foreach (var seatId in newlyAddedSeats)
                    {
                        try { await RemoveSeatFromSetIndexAsync(showtimeId, seatId, CancellationToken.None); }
                        catch (Exception rbEx) { _logger.LogError(rbEx, "Rollback failed to remove seat {SeatId} from set index on Showtime {ShowtimeId}", seatId, showtimeId); }
                    }

                    // 2. Restore overwritten existing seats with original TTL (never immortal, never expired)
                    var rbNow = DateTime.UtcNow;
                    foreach (var kvp in originalExistingSeatJsons)
                    {
                        await RestoreSeatLockAsync(showtimeId, kvp.Key, kvp.Value, rbNow);
                    }

                    // 3. Restore session record with bounded TTL
                    await RestoreSessionAsync(showtimeId, sessionKey, existingSessionJson, rbNow);

                    // 4. Restore set index with 24-hr TTL
                    await RestoreSetIndexAsync(showtimeId, setKey, originalSetIndexJson);

                    throw;
                }

                if (!isMemRetry)
                {
                    await NotifySeatsLockedBulkAsync(showtimeId, lockedSeats, userId ?? string.Empty, sessionId ?? string.Empty, opLockVersion, cancellationToken);
                }

                return new SeatLockResult
                {
                    Success = true,
                    Message = "Giữ ghế thành công.",
                    LockedSeats = lockedSeats,
                    ExpiredAt = sessionExpiredAt,
                    RemainingSeconds = remaining,
                    LockTokens = lockTokens,
                    LockVersion = opLockVersion
                };
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Unlocks a single seat. Automatically unlocks couple pair if applicable.
        /// </summary>
        [Obsolete("Force unlock is deprecated and PendingBooking cannot be bypassed. Use UnlockBookingSeatsAsync for booking releases.")]
        public async Task<SeatLockResult> UnlockSeatAsync(int showtimeId, int seatId, string userId, string sessionId, bool force = false, string? lockToken = null, CancellationToken cancellationToken = default)
        {
            var (coupleOk, couplePartners) = await GetCouplePartnersAsync(showtimeId, cancellationToken);
            if (!coupleOk && !force)
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = "Không thể xác thực cấu hình sơ đồ ghế. Vui lòng thử lại sau giây lát."
                };
            }

            var seatsToUnlock = new List<int> { seatId };
            var tokens = new Dictionary<int, string>();
            if (!string.IsNullOrEmpty(lockToken)) tokens[seatId] = lockToken;

            if (couplePartners.TryGetValue(seatId, out int partnerId) && !seatsToUnlock.Contains(partnerId))
            {
                seatsToUnlock.Add(partnerId);
            }

            return await UnlockMultipleSeatsAsync(showtimeId, seatsToUnlock, userId, sessionId, force, tokens, cancellationToken);
        }

        [Obsolete("Force unlock is deprecated and PendingBooking cannot be bypassed. Use UnlockBookingSeatsAsync for booking releases.")]
        public Task<SeatLockResult> UnlockMultipleSeatsAsync(int showtimeId, List<int> seatIds, string userId, string sessionId, bool force = false, CancellationToken cancellationToken = default)
        {
            return UnlockMultipleSeatsAsync(showtimeId, seatIds, userId, sessionId, force, lockTokens: null, cancellationToken);
        }

        /// <summary>
        /// Unlocks multiple seats atomically via Lua script.
        /// Distinguishes between successful release, not found, unauthorized, and pending booking protection.
        /// Guaranteed 2-Phase All-or-Nothing: if any seat fails check, no keys are deleted.
        /// </summary>
        [Obsolete("Force unlock is deprecated and PendingBooking cannot be bypassed. Use UnlockBookingSeatsAsync for booking releases.")]
        public async Task<SeatLockResult> UnlockMultipleSeatsAsync(int showtimeId, List<int> seatIds, string userId, string sessionId, bool force, Dictionary<int, string>? lockTokens, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Unlocking multiple seats [{Seats}] for Showtime {ShowtimeId}, User {UserId}, Session {SessionId} (Force: {Force})",
                seatIds != null ? string.Join(",", seatIds) : "null", showtimeId, userId, sessionId, force);

            if (seatIds == null || !seatIds.Any())
            {
                return new SeatLockResult { Success = true, Message = "Danh sách ghế rỗng." };
            }

            var distinctSeatIds = seatIds.Distinct().ToList();

            // Guard against releasing only half a couple seat during normal client actions
            if (!force)
            {
                var (coupleOk, couplePartners) = await GetCouplePartnersAsync(showtimeId, cancellationToken);
                if (!coupleOk)
                {
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không thể xác thực cấu hình sơ đồ ghế. Vui lòng thử lại sau giây lát."
                    };
                }

                foreach (var seatId in distinctSeatIds)
                {
                    if (couplePartners.TryGetValue(seatId, out int partnerId) && !distinctSeatIds.Contains(partnerId))
                    {
                        return new SeatLockResult
                        {
                            Success = false,
                            Message = $"Không thể bỏ chọn một nửa ghế đôi. Vui lòng bỏ chọn cả cặp ghế {seatId} và {partnerId}.",
                            FailedSeats = new List<int> { seatId }
                        };
                    }
                }
            }

            lockTokens ??= new Dictionary<int, string>();

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Fail-closed mode active.");
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giải phóng ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }

                var indexKey = (RedisKey)GetShowtimeAllSeatsKey(showtimeId);
                var sessionKey = (RedisKey)GetSessionKey(showtimeId, sessionId, userId);
                var versionKey = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";

                var keys = new List<RedisKey> { indexKey, sessionKey, versionKey };
                foreach (var id in distinctSeatIds)
                {
                    keys.Add((RedisKey)GetSeatKey(showtimeId, id));
                }

                var tokensPayload = new Dictionary<string, string>();
                foreach (var kvp in lockTokens)
                {
                    tokensPayload[kvp.Key.ToString()] = kvp.Value;
                }

                var scriptArgs = new RedisValue[]
                {
                    force ? "1" : "0",
                    userId ?? string.Empty,
                    sessionId ?? string.Empty,
                    JsonSerializer.Serialize(distinctSeatIds),
                    JsonSerializer.Serialize(tokensPayload)
                };

                try
                {
                    var evalResult = await _redisDb.ScriptEvaluateAsync(AtomicMultiUnlockLua, keys.ToArray(), scriptArgs);
                    if (!evalResult.IsNull)
                    {
                        var jsonDoc = JsonDocument.Parse(evalResult.ToString());
                        var root = jsonDoc.RootElement;
                        bool success = root.GetProperty("success").GetBoolean();

                        var unlockedList = new List<int>();
                        foreach (var item in root.GetProperty("unlockedSeats").EnumerateArray())
                        {
                            unlockedList.Add(item.GetInt32());
                        }

                        var failedList = new List<int>();
                        foreach (var item in root.GetProperty("failedSeats").EnumerateArray())
                        {
                            failedList.Add(item.GetInt32());
                        }

                        long unlockVersion = root.TryGetProperty("lockVersion", out var lvProp) ? lvProp.GetInt64() : 0;

                        // Broadcast only when state actually changed
                        if (unlockedList.Any())
                        {
                            await NotifySeatsReleasedBulkAsync(showtimeId, unlockedList, userId ?? string.Empty, "seat_unlocked", unlockVersion, cancellationToken);
                        }

                        string message = success ? "Ghế đã được mở khóa thành công." : "Một số ghế không thể mở khóa.";
                        if (root.GetProperty("pendingBookingSeats").GetArrayLength() > 0)
                        {
                            message = "Khóa thuộc Booking đang xử lý thanh toán, không thể hủy bằng thao tác bỏ chọn ghế thông thường.";
                        }
                        else if (root.GetProperty("unauthorizedSeats").GetArrayLength() > 0)
                        {
                            message = "Bạn không có quyền mở khóa một số ghế đã chọn.";
                        }

                        return new SeatLockResult
                        {
                            Success = success,
                            Message = message,
                            LockedSeats = unlockedList,
                            FailedSeats = failedList,
                            LockVersion = unlockVersion
                        };
                    }

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không nhận được phản hồi từ dịch vụ mở khóa ghế."
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Redis execution failed for UnlockMultipleSeatsAsync on Showtime {ShowtimeId}. Fail-closed mode active.", showtimeId);
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giải phóng ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }
            }

            // Single-Instance Development Mode (Used ONLY when Redis is not configured: _redisConnection == null)
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                // Phase 1: 2-Phase All-or-Nothing check before any mutations
                var toUnlock = new List<(string Key, int SeatId)>();
                var failedSeats = new List<int>();
                var pendingBookingSeats = new List<int>();
                var unauthorizedSeats = new List<int>();
                var notFoundSeats = new List<int>();

                foreach (var seatId in distinctSeatIds)
                {
                    var key = GetSeatKey(showtimeId, seatId);
                    var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                    if (lockInfo == null)
                    {
                        notFoundSeats.Add(seatId);
                        continue;
                    }

                    if (lockInfo.HoldType == "PendingBooking" || lockInfo.HoldType == "Booked")
                    {
                        pendingBookingSeats.Add(seatId);
                        failedSeats.Add(seatId);
                        continue;
                    }

                    bool isOwner = false;
                    bool tokenMismatch = false;
                    if (lockTokens.TryGetValue(seatId, out var token) && !string.IsNullOrEmpty(token))
                    {
                        if (string.IsNullOrEmpty(lockInfo.LockToken) || lockInfo.LockToken != token)
                        {
                            tokenMismatch = true;
                        }
                    }

                    if (tokenMismatch)
                    {
                        isOwner = false;
                    }
                    else if (lockTokens.TryGetValue(seatId, out var validToken) && !string.IsNullOrEmpty(validToken) && lockInfo.LockToken == validToken)
                    {
                        isOwner = true;
                    }
                    else if (!string.IsNullOrEmpty(lockInfo.UserId) && !string.IsNullOrEmpty(lockInfo.SessionId))
                    {
                        isOwner = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId) &&
                                  (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                    }
                    else if (!string.IsNullOrEmpty(lockInfo.SessionId))
                    {
                        isOwner = (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                    }
                    else if (!string.IsNullOrEmpty(lockInfo.UserId))
                    {
                        isOwner = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId);
                    }

                    if (!isOwner)
                    {
                        unauthorizedSeats.Add(seatId);
                        failedSeats.Add(seatId);
                        continue;
                    }

                    toUnlock.Add((key, seatId));
                }

                // If ANY seat failed check, abort completely! Zero keys deleted!
                if (failedSeats.Any())
                {
                    string msg = pendingBookingSeats.Any()
                        ? "Khóa thuộc Booking đang xử lý thanh toán, không thể hủy bằng thao tác bỏ chọn ghế thông thường."
                        : "Bạn không có quyền mở khóa một số ghế đã chọn.";

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = msg,
                        LockedSeats = new List<int>(),
                        FailedSeats = failedSeats
                    };
                }

                // Snapshot pre-mutation state for Memory Fallback rollback
                var setKey = GetShowtimeAllSeatsKey(showtimeId);
                var originalSetIndexJson = await _cache.GetStringAsync(setKey, cancellationToken);
                var originalSeatJsons = new Dictionary<string, string>();
                foreach (var item in toUnlock)
                {
                    var sJson = await _cache.GetStringAsync(item.Key, cancellationToken);
                    if (sJson != null) originalSeatJsons[item.Key] = sJson;
                }
                var sessionKey = GetSessionKey(showtimeId, sessionId, userId);
                var originalSessionJson = await _cache.GetStringAsync(sessionKey, cancellationToken);

                var unlockedSeats = new List<int>();

                try
                {
                    // Phase 2: All seats valid, execute deletions
                    foreach (var seatId in notFoundSeats)
                    {
                        await RemoveSeatFromSetIndexAsync(showtimeId, seatId, cancellationToken);
                    }

                    foreach (var item in toUnlock)
                    {
                        await _cache.RemoveAsync(item.Key, cancellationToken);
                        await RemoveSeatFromSetIndexAsync(showtimeId, item.SeatId, cancellationToken);
                        unlockedSeats.Add(item.SeatId);
                    }

                    // Update session seats in memory cache
                    if (originalSessionJson != null)
                    {
                        try
                        {
                            var sDoc = JsonDocument.Parse(originalSessionJson).RootElement;
                            var sExp = ParseUtc(sDoc.GetProperty("ExpiredAt").GetString()!);
                            var sLocked = ParseUtc(sDoc.GetProperty("LockedAt").GetString()!);
                            long? expMs = sDoc.TryGetProperty("ExpiresAtMs", out var eProp) ? eProp.GetInt64() : null;
                            long? lockMs = sDoc.TryGetProperty("LockedAtMs", out var lProp) ? lProp.GetInt64() : null;
                            var remainingSeats = new List<int>();
                            if (sDoc.TryGetProperty("Seats", out var sProp))
                            {
                                foreach (var sItem in sProp.EnumerateArray())
                                {
                                    int id = sItem.GetInt32();
                                    if (!unlockedSeats.Contains(id) && !notFoundSeats.Contains(id))
                                    {
                                        remainingSeats.Add(id);
                                    }
                                }
                            }
                            if (remainingSeats.Count == 0)
                            {
                                await _cache.RemoveAsync(sessionKey, cancellationToken);
                            }
                            else
                            {
                                var updatedPayload = JsonSerializer.Serialize(new
                                {
                                    LockedAt = sLocked,
                                    ExpiredAt = sExp,
                                    ExpiresAtMs = expMs,
                                    LockedAtMs = lockMs,
                                    Seats = remainingSeats,
                                    Status = "Active"
                                });
                                await _cache.SetStringAsync(sessionKey, updatedPayload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
                            }
                        }
                        catch { /* ignore */ }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to unlock seats in cache on Showtime {ShowtimeId}. Rolling back.", showtimeId);

                    // 1. Restore deleted seat keys with original TTL (skip expired)
                    var rbNow = DateTime.UtcNow;
                    foreach (var kvp in originalSeatJsons)
                    {
                        await RestoreSeatLockAsync(showtimeId, kvp.Key, kvp.Value, rbNow);
                    }

                    // 2. Restore session record with bounded TTL
                    await RestoreSessionAsync(showtimeId, sessionKey, originalSessionJson, rbNow);

                    // 3. Restore set index with 24-hr TTL
                    await RestoreSetIndexAsync(showtimeId, setKey, originalSetIndexJson);

                    throw;
                }

                long unlockVersion = GenerateLockVersion();
                if (unlockedSeats.Any())
                {
                    await NotifySeatsReleasedBulkAsync(showtimeId, unlockedSeats, userId ?? string.Empty, "seat_unlocked", unlockVersion, cancellationToken);
                }

                return new SeatLockResult
                {
                    Success = true,
                    Message = "Ghế đã được mở khóa thành công.",
                    LockedSeats = unlockedSeats,
                    FailedSeats = new List<int>(),
                    LockVersion = unlockVersion
                };
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Transitions temporary seat locks to a confirmed Pending Booking atomically.
        /// Strictly validates ownership, showtime, and expiration. Does not extend TTL.
        /// </summary>
        public async Task<SeatLockResult> TransitionSeatsToBookingAsync(int showtimeId, List<int> seatIds, string userId, string sessionId, int bookingId, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Transitioning seats [{Seats}] to Booking {BookingId} for Showtime {ShowtimeId}, User {UserId}",
                seatIds != null ? string.Join(",", seatIds) : "null", bookingId, showtimeId, userId);

            if (showtimeId <= 0 || seatIds == null || !seatIds.Any() || bookingId <= 0)
            {
                return new SeatLockResult { Success = false, Message = "Yêu cầu chuyển đổi không hợp lệ." };
            }

            var distinctSeatIds = seatIds.Distinct().ToList();

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Fail-closed mode active.");
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ chuyển khóa ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }

                var versionKey = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";
                var keys = new List<RedisKey> { versionKey };
                foreach (var id in distinctSeatIds)
                {
                    keys.Add((RedisKey)GetSeatKey(showtimeId, id));
                }

                var scriptArgs = new RedisValue[]
                {
                    showtimeId.ToString(),
                    userId ?? string.Empty,
                    sessionId ?? string.Empty,
                    bookingId.ToString(),
                    JsonSerializer.Serialize(distinctSeatIds)
                };

                try
                {
                    var evalResult = await _redisDb.ScriptEvaluateAsync(AtomicTransitionToBookingLua, keys.ToArray(), scriptArgs);
                    if (!evalResult.IsNull)
                    {
                        var jsonDoc = JsonDocument.Parse(evalResult.ToString());
                        var root = jsonDoc.RootElement;
                        bool success = root.GetProperty("success").GetBoolean();

                        if (success)
                        {
                            var transitionedList = new List<int>();
                            foreach (var item in root.GetProperty("transitionedSeats").EnumerateArray())
                            {
                                transitionedList.Add(item.GetInt32());
                            }

                            var expStr = root.GetProperty("expiredAt").GetString();
                            var expiredAt = ParseUtc(expStr!);
                            var remainingSecs = root.GetProperty("remainingSeconds").GetInt32();
                            long opLockVersion = root.TryGetProperty("lockVersion", out var lvProp) ? lvProp.GetInt64() : 0;

                            return new SeatLockResult
                            {
                                Success = true,
                                Message = "Chuyển khóa ghế sang đơn hàng chờ thanh toán thành công.",
                                LockedSeats = transitionedList,
                                ExpiredAt = expiredAt,
                                RemainingSeconds = remainingSecs,
                                LockVersion = opLockVersion
                            };
                        }
                        else
                        {
                            var msg = root.TryGetProperty("message", out var mProp) ? mProp.GetString() : "Không thể chuyển khóa ghế.";
                            var failedSeat = root.TryGetProperty("failedSeat", out var fProp) ? fProp.GetInt32() : 0;
                            return new SeatLockResult
                            {
                                Success = false,
                                Message = msg ?? "Chuyển khóa ghế thất bại.",
                                FailedSeats = failedSeat > 0 ? new List<int> { failedSeat } : new List<int>()
                            };
                        }
                    }

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không nhận được phản hồi từ dịch vụ chuyển khóa ghế."
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Redis execution failed for TransitionSeatsToBookingAsync on Showtime {ShowtimeId}. Fail-closed mode active.", showtimeId);
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ chuyển khóa ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }
            }

            // Single-Instance Development Mode (Used ONLY when Redis is not configured: _redisConnection == null)
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var now = DateTime.UtcNow;
                var lockInfos = new List<SeatLockInfo>();

                foreach (var seatId in distinctSeatIds)
                {
                    var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                    if (lockInfo == null || lockInfo.ExpiredAt <= now)
                    {
                        return new SeatLockResult { Success = false, Message = $"Ghế {seatId} đã hết hạn hoặc không tồn tại.", FailedSeats = new List<int> { seatId } };
                    }

                    bool isMine = false;
                    if (!string.IsNullOrEmpty(lockInfo.UserId) && !string.IsNullOrEmpty(lockInfo.SessionId))
                    {
                        isMine = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId) &&
                                 (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                    }
                    else if (!string.IsNullOrEmpty(lockInfo.SessionId))
                    {
                        isMine = (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                    }
                    else if (!string.IsNullOrEmpty(lockInfo.UserId))
                    {
                        isMine = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId);
                    }

                    if (!isMine)
                    {
                        return new SeatLockResult { Success = false, Message = $"Bạn không sở hữu khóa ghế {seatId}.", FailedSeats = new List<int> { seatId } };
                    }

                    if (lockInfo.ShowtimeId != showtimeId)
                    {
                        return new SeatLockResult { Success = false, Message = $"Ghế {seatId} không thuộc suất chiếu {showtimeId}.", FailedSeats = new List<int> { seatId } };
                    }

                    if (lockInfo.HoldType == "Booked" || (lockInfo.HoldType == "PendingBooking" && lockInfo.BookingId.HasValue && lockInfo.BookingId.Value != bookingId))
                    {
                        return new SeatLockResult { Success = false, Message = $"Ghế {seatId} đã thuộc về đơn hàng {lockInfo.BookingId?.ToString() ?? "khác"}.", FailedSeats = new List<int> { seatId } };
                    }

                    lockInfos.Add(lockInfo);
                }

                // Snapshot pre-mutation state for Memory Fallback rollback
                var originalSeatJsons = new Dictionary<string, string>();
                foreach (var info in lockInfos)
                {
                    var key = GetSeatKey(showtimeId, info.SeatId);
                    var oldJson = await _cache.GetStringAsync(key, cancellationToken);
                    if (oldJson != null) originalSeatJsons[key] = oldJson;
                }

                long opLockVersion = GenerateLockVersion();
                DateTime earliestExp = DateTime.MaxValue;

                try
                {
                    // All seats valid: commit transition
                    foreach (var info in lockInfos)
                    {
                        info.HoldType = "PendingBooking";
                        info.BookingId = bookingId;
                        info.LockVersion = opLockVersion;
                        if (!string.IsNullOrEmpty(userId)) info.UserId = userId;

                        var key = GetSeatKey(showtimeId, info.SeatId);
                        var json = JsonSerializer.Serialize(info);
                        await _cache.SetStringAsync(key, json, new DistributedCacheEntryOptions { AbsoluteExpiration = info.ExpiredAt }, cancellationToken);

                        if (info.ExpiredAt < earliestExp) earliestExp = info.ExpiredAt;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to transition seats to booking in cache on Showtime {ShowtimeId}. Rolling back.", showtimeId);
                    var rbNow = DateTime.UtcNow;
                    foreach (var kvp in originalSeatJsons)
                    {
                        await RestoreSeatLockAsync(showtimeId, kvp.Key, kvp.Value, rbNow);
                    }
                    throw;
                }

                return new SeatLockResult
                {
                    Success = true,
                    Message = "Chuyển khóa ghế thành công.",
                    LockedSeats = distinctSeatIds,
                    ExpiredAt = earliestExp,
                    RemainingSeconds = (int)Math.Max(0, (earliestExp - now).TotalSeconds),
                    LockVersion = opLockVersion
                };
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Reverts seat locks belonging to a Pending Booking back to TemporarySelection hold.
        /// Preserves remaining TTL and original lock token (zero TTL extension).
        /// Re-associates the lock with the user's active session.
        /// </summary>
        public async Task<SeatLockResult> RevertBookingSeatsToHoldAsync(
            int bookingId,
            int showtimeId,
            List<int> seatIds,
            string userId,
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Reverting seats [{Seats}] from Booking {BookingId} back to hold for User {UserId}, Session {SessionId} on Showtime {ShowtimeId}",
                seatIds != null ? string.Join(",", seatIds) : "null", bookingId, userId, sessionId, showtimeId);

            if (showtimeId <= 0 || seatIds == null || !seatIds.Any())
            {
                return new SeatLockResult { Success = true, Message = "Danh sách ghế rỗng hoặc suất chiếu không hợp lệ." };
            }

            var distinctSeatIds = seatIds.Distinct().ToList();

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Fail-closed mode active.");
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giữ ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }

                var versionKey = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";
                var sessionKey = (RedisKey)GetSessionKey(showtimeId, sessionId, userId);
                var keys = new List<RedisKey> { versionKey, sessionKey };
                foreach (var id in distinctSeatIds)
                {
                    keys.Add((RedisKey)GetSeatKey(showtimeId, id));
                }

                var scriptArgs = new RedisValue[]
                {
                    showtimeId.ToString(),
                    userId ?? string.Empty,
                    sessionId ?? string.Empty,
                    bookingId.ToString(),
                    JsonSerializer.Serialize(distinctSeatIds)
                };

                try
                {
                    var evalResult = await _redisDb.ScriptEvaluateAsync(AtomicRevertBookingToHoldLua, keys.ToArray(), scriptArgs);
                    if (!evalResult.IsNull)
                    {
                        var jsonDoc = JsonDocument.Parse(evalResult.ToString());
                        var root = jsonDoc.RootElement;
                        bool success = root.GetProperty("success").GetBoolean();

                        if (success)
                        {
                            var revertedList = new List<int>();
                            if (root.TryGetProperty("revertedSeats", out var revProp))
                            {
                                foreach (var item in revProp.EnumerateArray())
                                {
                                    revertedList.Add(item.GetInt32());
                                }
                            }

                            DateTime? expiredAt = null;
                            if (root.TryGetProperty("expiredAt", out var expProp) && expProp.ValueKind == JsonValueKind.String)
                            {
                                var expStr = expProp.GetString();
                                if (!string.IsNullOrEmpty(expStr))
                                {
                                    expiredAt = ParseUtc(expStr);
                                }
                            }

                            int remainingSecs = root.TryGetProperty("remainingSeconds", out var remProp) ? remProp.GetInt32() : 0;
                            long opLockVersion = root.TryGetProperty("lockVersion", out var lvProp) ? lvProp.GetInt64() : 0;

                            await NotifySeatsLockedBulkAsync(showtimeId, revertedList, userId, sessionId, opLockVersion, cancellationToken);

                            return new SeatLockResult
                            {
                                Success = true,
                                Message = "Chuyển khóa ghế về phiên chọn ghế thành công.",
                                LockedSeats = revertedList,
                                ExpiredAt = expiredAt,
                                RemainingSeconds = remainingSecs,
                                LockVersion = opLockVersion
                            };
                        }
                    }

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không thể chuyển khóa ghế về phiên chọn ghế."
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Redis execution failed for RevertBookingSeatsToHoldAsync on Booking {BookingId}, Showtime {ShowtimeId}. Fail-closed mode active.", bookingId, showtimeId);
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giữ ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }
            }

            // Single-Instance Fallback Mode
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var now = DateTime.UtcNow;
                var revertedSeats = new List<int>();
                DateTime earliestExp = DateTime.MaxValue;

                foreach (var seatId in distinctSeatIds)
                {
                    var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                    if (lockInfo != null && lockInfo.ExpiredAt > now)
                    {
                        bool canRevert = (lockInfo.BookingId.HasValue && lockInfo.BookingId.Value == bookingId) ||
                                         (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId) ||
                                         (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId);

                        if (canRevert)
                        {
                            lockInfo.HoldType = "TemporarySelection";
                            lockInfo.BookingId = null;
                            if (!string.IsNullOrEmpty(sessionId)) lockInfo.SessionId = sessionId;
                            if (!string.IsNullOrEmpty(userId)) lockInfo.UserId = userId;

                            var key = GetSeatKey(showtimeId, seatId);
                            var json = JsonSerializer.Serialize(lockInfo);
                            await _cache.SetStringAsync(key, json, new DistributedCacheEntryOptions { AbsoluteExpiration = lockInfo.ExpiredAt }, cancellationToken);

                            revertedSeats.Add(seatId);
                            if (lockInfo.ExpiredAt < earliestExp) earliestExp = lockInfo.ExpiredAt;
                        }
                    }
                }

                long fallbackLockVersion = GenerateLockVersion();
                await NotifySeatsLockedBulkAsync(showtimeId, revertedSeats, userId, sessionId, fallbackLockVersion, cancellationToken);

                return new SeatLockResult
                {
                    Success = true,
                    Message = "Chuyển khóa ghế về phiên chọn ghế thành công.",
                    LockedSeats = revertedSeats,
                    ExpiredAt = earliestExp == DateTime.MaxValue ? null : earliestExp,
                    RemainingSeconds = earliestExp == DateTime.MaxValue ? 0 : (int)Math.Max(0, (earliestExp - now).TotalSeconds),
                    LockVersion = fallbackLockVersion
                };
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Releases seat locks belonging to a specific Pending Booking atomically.
        /// Strictly validates BookingId, ShowtimeId, and HoldType == 'PendingBooking'.
        /// Guaranteed All-or-Nothing: if any seat is already locked by another booking/user,
        /// or belongs to another showtime, no locks are deleted and double booking is prevented.
        /// </summary>
        public async Task<SeatLockResult> UnlockBookingSeatsAsync(int bookingId, int showtimeId, List<int> seatIds, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Unlocking seats [{Seats}] for Booking {BookingId} on Showtime {ShowtimeId}",
                seatIds != null ? string.Join(",", seatIds) : "null", bookingId, showtimeId);

            if (bookingId <= 0)
            {
                return new SeatLockResult { Success = false, Message = "BookingId không hợp lệ." };
            }

            if (showtimeId <= 0)
            {
                return new SeatLockResult { Success = false, Message = "ShowtimeId không hợp lệ." };
            }

            if (seatIds == null || !seatIds.Any())
            {
                return new SeatLockResult { Success = true, Message = "Danh sách ghế rỗng." };
            }

            var distinctSeatIds = seatIds.Distinct().ToList();

            // Guard against releasing only half a couple seat during booking cancellation
            var (coupleOk, couplePartners) = await GetCouplePartnersAsync(showtimeId, cancellationToken);
            if (coupleOk)
            {
                foreach (var seatId in distinctSeatIds)
                {
                    if (couplePartners.TryGetValue(seatId, out int partnerId) && !distinctSeatIds.Contains(partnerId))
                    {
                        return new SeatLockResult
                        {
                            Success = false,
                            Message = $"Dữ liệu đơn hàng không hợp lệ: thiếu ghế đối tác của ghế đôi ({seatId} và {partnerId}).",
                            FailedSeats = new List<int> { seatId }
                        };
                    }
                }
            }

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Fail-closed mode active.");
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giải phóng ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }

                var indexKey = (RedisKey)GetShowtimeAllSeatsKey(showtimeId);
                var versionKey = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";
                var keys = new List<RedisKey> { indexKey, versionKey };
                foreach (var id in distinctSeatIds)
                {
                    keys.Add((RedisKey)GetSeatKey(showtimeId, id));
                }

                var scriptArgs = new RedisValue[]
                {
                    bookingId.ToString(),
                    showtimeId.ToString(),
                    JsonSerializer.Serialize(distinctSeatIds)
                };

                try
                {
                    var evalResult = await _redisDb.ScriptEvaluateAsync(AtomicUnlockBookingSeatsLua, keys.ToArray(), scriptArgs);
                    if (!evalResult.IsNull)
                    {
                        var jsonDoc = JsonDocument.Parse(evalResult.ToString());
                        var root = jsonDoc.RootElement;
                        bool success = root.GetProperty("success").GetBoolean();

                        var unlockedList = new List<int>();
                        if (root.TryGetProperty("unlockedSeats", out var unProp))
                        {
                            foreach (var item in unProp.EnumerateArray())
                            {
                                unlockedList.Add(item.GetInt32());
                            }
                        }

                        var failedList = new List<int>();
                        if (root.TryGetProperty("failedSeats", out var failProp))
                        {
                            foreach (var item in failProp.EnumerateArray())
                            {
                                failedList.Add(item.GetInt32());
                            }
                        }

                        long unlockVersion = root.TryGetProperty("lockVersion", out var lvProp) ? lvProp.GetInt64() : 0;

                        // Broadcast SignalR event ONLY if at least one lock was actually deleted from Redis
                        if (unlockedList.Any())
                        {
                            await NotifySeatsReleasedBulkAsync(showtimeId, unlockedList, string.Empty, "booking_cancelled", unlockVersion, cancellationToken);
                        }

                        if (!success)
                        {
                            var msg = root.TryGetProperty("message", out var mProp) ? mProp.GetString() : "Không thể giải phóng ghế đơn hàng.";
                            _logger.LogWarning("UnlockBookingSeatsAsync ownership mismatch on Booking {BookingId}, Showtime {ShowtimeId}. Failed seats: [{Failed}]",
                                bookingId, showtimeId, string.Join(",", failedList));

                            return new SeatLockResult
                            {
                                Success = false,
                                Message = msg ?? "Khóa ghế không thuộc đơn hàng hoặc đã bị chiếm giữ bởi phiên khác.",
                                FailedSeats = failedList,
                                LockVersion = unlockVersion
                            };
                        }

                        return new SeatLockResult
                        {
                            Success = true,
                            Message = "Giải phóng ghế của đơn hàng thành công.",
                            LockedSeats = unlockedList,
                            FailedSeats = new List<int>(),
                            LockVersion = unlockVersion
                        };
                    }

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không nhận được phản hồi từ dịch vụ giải phóng ghế."
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Redis execution failed for UnlockBookingSeatsAsync on Booking {BookingId}, Showtime {ShowtimeId}. Fail-closed mode active.", bookingId, showtimeId);
                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Dịch vụ giải phóng ghế tạm thời không khả dụng do gián đoạn kết nối. Vui lòng thử lại."
                    };
                }
            }

            // Single-Instance Development Mode (Used ONLY when Redis is not configured: _redisConnection == null)
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                // Phase 1: All-or-Nothing check before mutations
                var toUnlock = new List<(string Key, int SeatId, string? SessionId, string? UserId)>();
                var alreadyAbsent = new List<int>();
                var ownershipMismatch = new List<int>();

                foreach (var seatId in distinctSeatIds)
                {
                    var key = GetSeatKey(showtimeId, seatId);
                    var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                    if (lockInfo == null)
                    {
                        alreadyAbsent.Add(seatId);
                        continue;
                    }

                    if (lockInfo.ShowtimeId == showtimeId &&
                        lockInfo.BookingId.HasValue &&
                        lockInfo.BookingId.Value == bookingId &&
                        lockInfo.HoldType == "PendingBooking")
                    {
                        toUnlock.Add((key, seatId, lockInfo.SessionId, lockInfo.UserId));
                    }
                    else
                    {
                        ownershipMismatch.Add(seatId);
                    }
                }

                // If ANY seat has ownership mismatch, abort completely! Zero keys deleted!
                if (ownershipMismatch.Any())
                {
                    _logger.LogWarning("UnlockBookingSeatsAsync single-instance mismatch for Booking {BookingId}, Showtime {ShowtimeId}. Failed seats: [{Failed}]",
                        bookingId, showtimeId, string.Join(",", ownershipMismatch));

                    return new SeatLockResult
                    {
                        Success = false,
                        Message = "Không thể giải phóng ghế: ghế không thuộc đơn hàng hoặc đã bị chiếm giữ bởi phiên khác.",
                        FailedSeats = ownershipMismatch
                    };
                }

                // Snapshot pre-mutation state for Memory Fallback rollback
                var setKey = GetShowtimeAllSeatsKey(showtimeId);
                var originalSetIndexJson = await _cache.GetStringAsync(setKey, cancellationToken);
                var originalSeatJsons = new Dictionary<string, string>();
                foreach (var item in toUnlock)
                {
                    var sJson = await _cache.GetStringAsync(item.Key, cancellationToken);
                    if (sJson != null) originalSeatJsons[item.Key] = sJson;
                }

                var affectedSessionKeys = toUnlock
                    .Select(u => GetSessionKey(showtimeId, u.SessionId, u.UserId))
                    .Distinct()
                    .ToList();

                var originalSessionJsons = new Dictionary<string, string>();
                foreach (var sKey in affectedSessionKeys)
                {
                    var sJson = await _cache.GetStringAsync(sKey, cancellationToken);
                    if (sJson != null) originalSessionJsons[sKey] = sJson;
                }

                var unlockedSeats = new List<int>();
                var sessionsToUpdate = new Dictionary<string, HashSet<int>>();

                try
                {
                    // Phase 2: All valid, commit removals
                    foreach (var absent in alreadyAbsent)
                    {
                        await RemoveSeatFromSetIndexAsync(showtimeId, absent, cancellationToken);
                    }

                    foreach (var item in toUnlock)
                    {
                        await _cache.RemoveAsync(item.Key, cancellationToken);
                        await RemoveSeatFromSetIndexAsync(showtimeId, item.SeatId, cancellationToken);
                        unlockedSeats.Add(item.SeatId);

                        var sKey = GetSessionKey(showtimeId, item.SessionId, item.UserId);
                        if (!sessionsToUpdate.TryGetValue(sKey, out var set))
                        {
                            set = new HashSet<int>();
                            sessionsToUpdate[sKey] = set;
                        }
                        set.Add(item.SeatId);
                    }

                    // Update session tracking for affected sessions
                    foreach (var (sKey, removedSeats) in sessionsToUpdate)
                    {
                        if (originalSessionJsons.TryGetValue(sKey, out var sJson) && sJson != null)
                        {
                            try
                            {
                                var sDoc = JsonDocument.Parse(sJson).RootElement;
                                var sExp = ParseUtc(sDoc.GetProperty("ExpiredAt").GetString()!);
                                var sLocked = ParseUtc(sDoc.GetProperty("LockedAt").GetString()!);
                                long? expMs = sDoc.TryGetProperty("ExpiresAtMs", out var eProp) ? eProp.GetInt64() : null;
                                long? lockMs = sDoc.TryGetProperty("LockedAtMs", out var lProp) ? lProp.GetInt64() : null;
                                var remainingSeats = new List<int>();
                                if (sDoc.TryGetProperty("Seats", out var sProp))
                                {
                                    foreach (var sItem in sProp.EnumerateArray())
                                    {
                                        int id = sItem.GetInt32();
                                        if (!removedSeats.Contains(id))
                                        {
                                            remainingSeats.Add(id);
                                        }
                                    }
                                }
                                if (remainingSeats.Count == 0)
                                {
                                    await _cache.RemoveAsync(sKey, cancellationToken);
                                }
                                else
                                {
                                    var updatedPayload = JsonSerializer.Serialize(new
                                    {
                                        LockedAt = sLocked,
                                        ExpiredAt = sExp,
                                        ExpiresAtMs = expMs,
                                        LockedAtMs = lockMs,
                                        Seats = remainingSeats,
                                        Status = "Active"
                                    });
                                    await _cache.SetStringAsync(sKey, updatedPayload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
                                }
                            }
                            catch { /* ignore */ }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to unlock booking seats in cache on Showtime {ShowtimeId}. Rolling back.", showtimeId);

                    // 1. Restore deleted seat keys with original TTL (skip expired)
                    var rbNow = DateTime.UtcNow;
                    foreach (var kvp in originalSeatJsons)
                    {
                        await RestoreSeatLockAsync(showtimeId, kvp.Key, kvp.Value, rbNow);
                    }

                    // 2. Restore affected session records with bounded TTL
                    foreach (var kvp in originalSessionJsons)
                    {
                        await RestoreSessionAsync(showtimeId, kvp.Key, kvp.Value, rbNow);
                    }

                    // 3. Restore set index with 24-hr TTL
                    await RestoreSetIndexAsync(showtimeId, setKey, originalSetIndexJson);

                    throw;
                }

                long unlockVersion = GenerateLockVersion();
                if (unlockedSeats.Any())
                {
                    await NotifySeatsReleasedBulkAsync(showtimeId, unlockedSeats, string.Empty, "booking_cancelled", unlockVersion, cancellationToken);
                }

                return new SeatLockResult
                {
                    Success = true,
                    Message = "Giải phóng ghế của đơn hàng thành công.",
                    LockedSeats = unlockedSeats,
                    FailedSeats = new List<int>(),
                    LockVersion = unlockVersion
                };
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Returns all actively locked seats for a showtime, cleaning up any expired keys.
        /// </summary>
        public async Task<List<int>> GetLockedSeatsAsync(int showtimeId, CancellationToken cancellationToken = default)
        {
            var activeSeats = new List<int>();
            var expiredSeats = new List<int>();
            var now = DateTime.UtcNow;

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Returning empty list in Fail-Closed mode.");
                    return activeSeats;
                }

                try
                {
                    var indexKey = GetShowtimeAllSeatsKey(showtimeId);
                    var members = await _redisDb.SetMembersAsync(indexKey);
                    foreach (var member in members)
                    {
                        if (int.TryParse(member, out int seatId))
                        {
                            var info = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                            if (info != null && info.ExpiredAt > now)
                            {
                                activeSeats.Add(seatId);
                            }
                            else
                            {
                                expiredSeats.Add(seatId);
                            }
                        }
                    }

                    if (expiredSeats.Any())
                    {
                        var expiredValues = expiredSeats.Select(id => (RedisValue)id).ToArray();
                        await _redisDb.SetRemoveAsync(indexKey, expiredValues);
                    }

                    return activeSeats;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Redis execution failed for GetLockedSeatsAsync on Showtime {ShowtimeId}. Fail-closed mode active.", showtimeId);
                    return new List<int>();
                }
            }

            // In-Memory Fallback
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var setKey = GetShowtimeAllSeatsKey(showtimeId);
                var json = await _cache.GetStringAsync(setKey, cancellationToken);
                if (json == null) return activeSeats;

                var seatIds = JsonSerializer.Deserialize<List<int>>(json) ?? new List<int>();
                foreach (var seatId in seatIds)
                {
                    var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                    if (lockInfo != null && lockInfo.ExpiredAt > now)
                    {
                        activeSeats.Add(seatId);
                    }
                    else
                    {
                        expiredSeats.Add(seatId);
                    }
                }

                if (expiredSeats.Any())
                {
                    seatIds.RemoveAll(id => expiredSeats.Contains(id));
                    await _cache.SetStringAsync(setKey, JsonSerializer.Serialize(seatIds), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
                }

                return activeSeats;
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Retrieves seat lock information metadata.
        /// </summary>
        public async Task<SeatLockInfo?> GetSeatLockInfoAsync(int showtimeId, int seatId, CancellationToken cancellationToken = default)
        {
            var key = GetSeatKey(showtimeId, seatId);
            string? json;
            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Returning null in Fail-Closed mode.");
                    return null;
                }

                try
                {
                    json = await _redisDb.StringGetAsync(key);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to retrieve seat lock info from Redis for Showtime {ShowtimeId}, Seat {SeatId}. Fail-closed mode active.", showtimeId, seatId);
                    return null;
                }
            }
            else
            {
                json = await _cache.GetStringAsync(key, cancellationToken);
            }

            if (json == null) return null;

            try
            {
                var info = JsonSerializer.Deserialize<SeatLockInfo>(json);
                if (info != null)
                {
                    if (info.ExpiredAt == default && info.ExpiresAtMs.HasValue && info.ExpiresAtMs.Value > 0)
                    {
                        info.ExpiredAt = DateTimeOffset.FromUnixTimeMilliseconds(info.ExpiresAtMs.Value).UtcDateTime;
                    }
                    if (info.LockedAt == default && info.LockedAtMs.HasValue && info.LockedAtMs.Value > 0)
                    {
                        info.LockedAt = DateTimeOffset.FromUnixTimeMilliseconds(info.LockedAtMs.Value).UtcDateTime;
                    }
                }
                return info;
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Failed to deserialize seat lock info for Showtime {ShowtimeId}, Seat {SeatId}", showtimeId, seatId);
                return null;
            }
        }

        /// <summary>
        /// Checks if a seat is currently locked.
        /// </summary>
        public async Task<bool> IsSeatLockedAsync(int showtimeId, int seatId, CancellationToken cancellationToken = default)
        {
            var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
            return lockInfo != null && lockInfo.ExpiredAt > DateTime.UtcNow;
        }

        /// <summary>
        /// Cleans up expired locks idempotently and broadcasts bulk expiration event.
        /// Uses atomic Lua script in Redis mode to guarantee no active or newly acquired locks are deleted.
        /// </summary>
        public async Task ReleaseExpiredLocksAsync(int showtimeId, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Scanning for expired seat locks on Showtime {ShowtimeId}", showtimeId);

            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Skipping expired lock sweep in Fail-Closed mode.");
                    return;
                }

                try
                {
                    var indexKey = (RedisKey)GetShowtimeAllSeatsKey(showtimeId);
                    var versionKey = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";
                    var prefix = $"{{seatlock:showtime:{showtimeId}}}";
                    var evalResult = await _redisDb.ScriptEvaluateAsync(
                        AtomicCleanupExpiredSeatsLua,
                        new RedisKey[] { indexKey, versionKey },
                        new RedisValue[] { prefix }
                    );

                    if (!evalResult.IsNull)
                    {
                        var jsonDoc = JsonDocument.Parse(evalResult.ToString());
                        var sweptList = new List<int>();
                        if (jsonDoc.RootElement.TryGetProperty("expiredSeats", out var expProp))
                        {
                            foreach (var item in expProp.EnumerateArray())
                            {
                                sweptList.Add(item.GetInt32());
                            }
                        }
                        long sweepVersion = jsonDoc.RootElement.TryGetProperty("lockVersion", out var vProp) ? vProp.GetInt64() : 0;

                        if (sweptList.Any())
                        {
                            _logger.LogInformation("Swept expired seat locks [{Seats}] on Showtime {ShowtimeId}", string.Join(",", sweptList), showtimeId);
                            await NotifySeatsReleasedBulkAsync(showtimeId, sweptList, string.Empty, "seat_expired", sweepVersion, cancellationToken);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to sweep expired seat locks on Showtime {ShowtimeId}", showtimeId);
                }
                return;
            }

            // Single-Instance Development Mode (Used ONLY when Redis is not configured: _redisConnection == null)
            var semaphore = GetShowtimeLock(showtimeId);
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var expiredSeats = new List<int>();
                var now = DateTime.UtcNow;
                var setKey = GetShowtimeAllSeatsKey(showtimeId);
                var json = await _cache.GetStringAsync(setKey, cancellationToken);
                if (json != null)
                {
                    var seatIds = JsonSerializer.Deserialize<List<int>>(json) ?? new List<int>();
                    var remaining = new List<int>();

                    foreach (var seatId in seatIds)
                    {
                        var key = GetSeatKey(showtimeId, seatId);
                        var lockInfoJson = await _cache.GetStringAsync(key, cancellationToken);
                        if (lockInfoJson == null)
                        {
                            expiredSeats.Add(seatId);
                        }
                        else
                        {
                            SeatLockInfo? info = null;
                            try { info = JsonSerializer.Deserialize<SeatLockInfo>(lockInfoJson); } catch { }
                            if (info == null || info.ExpiredAt <= now)
                            {
                                expiredSeats.Add(seatId);
                                await _cache.RemoveAsync(key, cancellationToken);
                            }
                            else
                            {
                                remaining.Add(seatId);
                            }
                        }
                    }

                    await _cache.SetStringAsync(setKey, JsonSerializer.Serialize(remaining), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
                }

                if (expiredSeats.Any())
                {
                    _logger.LogInformation("Expiring seat locks [{Seats}] on Showtime {ShowtimeId}", string.Join(",", expiredSeats), showtimeId);
                    long sweepVersion = GenerateLockVersion();
                    await NotifySeatsReleasedBulkAsync(showtimeId, expiredSeats, string.Empty, "seat_expired", sweepVersion, cancellationToken);
                }
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Validates that a given user/session or lockToken owns the active seat lock.
        /// </summary>
        public async Task<bool> ValidateSeatOwnershipAsync(int showtimeId, int seatId, string userId, string sessionId, string? lockToken = null, CancellationToken cancellationToken = default)
        {
            var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
            if (lockInfo == null || lockInfo.ExpiredAt <= DateTime.UtcNow) return false;

            if (lockInfo.ShowtimeId != showtimeId) return false;

            // 1. If lockToken is provided, it must strictly match
            if (!string.IsNullOrEmpty(lockToken))
            {
                if (string.IsNullOrEmpty(lockInfo.LockToken) || lockInfo.LockToken != lockToken)
                {
                    return false;
                }
            }

            // 2. UserId and SessionId validation
            if (!string.IsNullOrEmpty(lockInfo.UserId) && !string.IsNullOrEmpty(lockInfo.SessionId))
            {
                return (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId) &&
                       (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
            }

            if (!string.IsNullOrEmpty(lockInfo.SessionId))
            {
                return !string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId;
            }

            if (!string.IsNullOrEmpty(lockInfo.UserId))
            {
                return !string.IsNullOrEmpty(userId) && lockInfo.UserId == userId;
            }

            return false;
        }

        /// <summary>
        /// Retrieves owner identity of the lock.
        /// </summary>
        public async Task<string?> GetSeatLockOwnerAsync(int showtimeId, int seatId, CancellationToken cancellationToken = default)
        {
            var info = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
            return info?.UserId;
        }

        /// <summary>
        /// Confirms/syncs the TTL of the specified seat locks WITHOUT extending beyond original ExpiredAt.
        /// This is a strictly read-only snapshot query for clients and never rewrites or extends Redis TTL.
        /// </summary>
        public async Task<SeatLockResult> RefreshSeatLockAsync(int showtimeId, List<int> seatIds, string userId, string sessionId, int minutes = 10, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Checking TTL snapshot of seat locks on Showtime {ShowtimeId} for User {UserId} Session {SessionId}", showtimeId, userId, sessionId);

            if (seatIds == null || !seatIds.Any())
            {
                return new SeatLockResult { Success = true, Message = "Danh sách ghế rỗng." };
            }

            var distinctSeatIds = seatIds.Distinct().ToList();
            var refreshedSeats = new List<int>();
            var failedSeats = new List<int>();
            var now = DateTime.UtcNow;
            DateTime earliestExpiration = DateTime.MaxValue;

            foreach (var seatId in distinctSeatIds)
            {
                var lockInfo = await GetSeatLockInfoAsync(showtimeId, seatId, cancellationToken);
                if (lockInfo == null || lockInfo.ExpiredAt <= now)
                {
                    failedSeats.Add(seatId);
                    continue;
                }

                bool isOwner = false;
                if (!string.IsNullOrEmpty(lockInfo.UserId) && !string.IsNullOrEmpty(lockInfo.SessionId))
                {
                    isOwner = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId) &&
                             (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                }
                else if (!string.IsNullOrEmpty(lockInfo.SessionId))
                {
                    isOwner = (!string.IsNullOrEmpty(sessionId) && lockInfo.SessionId == sessionId);
                }
                else if (!string.IsNullOrEmpty(lockInfo.UserId))
                {
                    isOwner = (!string.IsNullOrEmpty(userId) && lockInfo.UserId == userId);
                }

                if (!isOwner)
                {
                    failedSeats.Add(seatId);
                    continue;
                }

                refreshedSeats.Add(seatId);
                if (lockInfo.ExpiredAt < earliestExpiration)
                {
                    earliestExpiration = lockInfo.ExpiredAt;
                }
            }

            if (failedSeats.Any())
            {
                return new SeatLockResult
                {
                    Success = false,
                    Message = "Một số ghế đã hết hạn giữ chỗ hoặc không thuộc quyền sở hữu của bạn.",
                    LockedSeats = refreshedSeats,
                    FailedSeats = failedSeats
                };
            }

            var remainingSecs = earliestExpiration == DateTime.MaxValue ? 0 : (int)Math.Max(0, (earliestExpiration - now).TotalSeconds);

            return new SeatLockResult
            {
                Success = true,
                Message = "Thời gian giữ ghế còn hiệu lực.",
                LockedSeats = refreshedSeats,
                ExpiredAt = earliestExpiration == DateTime.MaxValue ? null : earliestExpiration,
                RemainingSeconds = remainingSecs
            };
        }

        #endregion

        #region Private Index and Notification Helpers

        private async Task AddSeatToSetIndexAsync(int showtimeId, int seatId, CancellationToken cancellationToken = default)
        {
            var key = GetShowtimeAllSeatsKey(showtimeId);
            var json = await _cache.GetStringAsync(key, cancellationToken);
            var list = json != null ? JsonSerializer.Deserialize<List<int>>(json) ?? new List<int>() : new List<int>();
            if (!list.Contains(seatId))
            {
                list.Add(seatId);
                await _cache.SetStringAsync(key, JsonSerializer.Serialize(list), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
            }
        }

        private async Task RemoveSeatFromSetIndexAsync(int showtimeId, int seatId, CancellationToken cancellationToken = default)
        {
            var key = GetShowtimeAllSeatsKey(showtimeId);
            var json = await _cache.GetStringAsync(key, cancellationToken);
            if (json != null)
            {
                var list = JsonSerializer.Deserialize<List<int>>(json) ?? new List<int>();
                if (list.Remove(seatId))
                {
                    await _cache.SetStringAsync(key, JsonSerializer.Serialize(list), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) }, cancellationToken);
                }
            }
        }

        private async Task RestoreSeatLockAsync(int showtimeId, string key, string json, DateTime now)
        {
            try
            {
                var info = JsonSerializer.Deserialize<SeatLockInfo>(json);
                if (info != null && info.ExpiredAt == default && info.ExpiresAtMs.HasValue)
                {
                    info.ExpiredAt = DateTimeOffset.FromUnixTimeMilliseconds(info.ExpiresAtMs.Value).UtcDateTime;
                }

                if (info != null && info.ExpiredAt > now)
                {
                    var options = new DistributedCacheEntryOptions { AbsoluteExpiration = info.ExpiredAt };
                    await _cache.SetStringAsync(key, json, options, CancellationToken.None);
                }
                else
                {
                    // Expired or invalid: do not restore. Clean up key and remove from set index so it cannot linger.
                    await _cache.RemoveAsync(key, CancellationToken.None);
                    if (info != null && info.SeatId > 0)
                    {
                        await RemoveSeatFromSetIndexAsync(showtimeId, info.SeatId, CancellationToken.None);
                    }
                }
            }
            catch (Exception rbEx)
            {
                _logger.LogError(rbEx, "Rollback failed to restore seat lock for key {Key} on Showtime {ShowtimeId}", key, showtimeId);
            }
        }

        private async Task RestoreSessionAsync(int showtimeId, string sessionKey, string? sessionJson, DateTime now)
        {
            try
            {
                if (sessionJson != null)
                {
                    bool isExpired = false;
                    try
                    {
                        using var doc = JsonDocument.Parse(sessionJson);
                        if (doc.RootElement.TryGetProperty("ExpiredAt", out var expProp))
                        {
                            var exp = ParseUtc(expProp.GetString()!);
                            if (exp <= now) isExpired = true;
                        }
                    }
                    catch
                    {
                        isExpired = true;
                    }

                    if (!isExpired)
                    {
                        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) };
                        await _cache.SetStringAsync(sessionKey, sessionJson, options, CancellationToken.None);
                    }
                    else
                    {
                        await _cache.RemoveAsync(sessionKey, CancellationToken.None);
                    }
                }
                else
                {
                    await _cache.RemoveAsync(sessionKey, CancellationToken.None);
                }
            }
            catch (Exception rbEx)
            {
                _logger.LogError(rbEx, "Rollback failed to restore session key {SessionKey} on Showtime {ShowtimeId}", sessionKey, showtimeId);
            }
        }

        private async Task RestoreSetIndexAsync(int showtimeId, string setKey, string? originalSetIndexJson)
        {
            try
            {
                if (originalSetIndexJson != null)
                {
                    var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) };
                    await _cache.SetStringAsync(setKey, originalSetIndexJson, options, CancellationToken.None);
                }
                else
                {
                    await _cache.RemoveAsync(setKey, CancellationToken.None);
                }
            }
            catch (Exception rbEx)
            {
                _logger.LogError(rbEx, "Rollback failed to restore set index key {SetKey} on Showtime {ShowtimeId}", setKey, showtimeId);
            }
        }

        private static long _sequenceCounter = 0;
        public static long GenerateLockVersion()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long seq = Interlocked.Increment(ref _sequenceCounter) % 10000;
            return now * 10000 + seq;
        }

        public async Task<long> GenerateLockVersionAsync(int showtimeId)
        {
            if (_isRedisConfigured)
            {
                if (_redisDb == null)
                {
                    _logger.LogError("Redis is configured but unavailable. Fail-closed mode active.");
                    throw new InvalidOperationException("Redis is unavailable for distributed lock version increment.");
                }

                try
                {
                    var key = (RedisKey)$"{{seatlock:showtime:{showtimeId}}}:version";
                    var version = await _redisDb.StringIncrementAsync(key);
                    await _redisDb.KeyExpireAsync(key, TimeSpan.FromDays(1));
                    return version;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to increment Redis lock version for showtime {ShowtimeId}.", showtimeId);
                    throw;
                }
            }

            return GenerateLockVersion();
        }

        private async Task NotifySeatsLockedBulkAsync(int showtimeId, List<int> seatIds, string userId, string sessionId, long lockVersion = 0, CancellationToken cancellationToken = default)
        {
            if (!seatIds.Any()) return;

            try
            {
                var groupName = $"Showtime_{showtimeId}";

                // 1. Bulk notification
                await _hubContext.Clients.Group(groupName).SendAsync("SeatsLocked", new
                {
                    showtimeId,
                    seatIds,
                    userId,
                    sessionId,
                    lockVersion
                }, cancellationToken);

                // 2. Backward compatibility: if single seat, also fire SeatLocked
                if (seatIds.Count == 1)
                {
                    await _hubContext.Clients.Group(groupName).SendAsync("SeatLocked", showtimeId, seatIds[0], userId, sessionId, lockVersion, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast SeatsLocked SignalR notification for Showtime {ShowtimeId}", showtimeId);
            }
        }

        private async Task NotifySeatsReleasedBulkAsync(int showtimeId, List<int> seatIds, string userId, string reason, long lockVersion = 0, CancellationToken cancellationToken = default)
        {
            if (!seatIds.Any()) return;

            try
            {
                var groupName = $"Showtime_{showtimeId}";

                // 1. Bulk notification
                await _hubContext.Clients.Group(groupName).SendAsync("SeatsReleased", new
                {
                    showtimeId,
                    seatIds,
                    userId,
                    reason,
                    lockVersion
                }, cancellationToken);

                // 2. Backward compatibility: if single seat, also fire SeatReleased
                if (seatIds.Count == 1)
                {
                    await _hubContext.Clients.Group(groupName).SendAsync("SeatReleased", showtimeId, seatIds[0], reason, lockVersion, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast SeatsReleased SignalR notification for Showtime {ShowtimeId}", showtimeId);
            }
        }

        #endregion
    }
}
