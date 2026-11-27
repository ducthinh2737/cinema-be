using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using AutoMapper;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Showtimes;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.Services.Implementations;

namespace CinemaBooking.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ShowtimesController : ControllerBase
    {
        private readonly IShowtimeService _showtimeService;
        private readonly ISeatLockService _seatLockService;
        private readonly CinemaDbContext _context;
        private readonly IMapper _mapper;
        private readonly IBatchShowtimeService _batchShowtimeService;

        public ShowtimesController(
            IShowtimeService showtimeService,
            ISeatLockService seatLockService,
            CinemaDbContext context,
            IMapper mapper,
            IBatchShowtimeService batchShowtimeService)
        {
            _showtimeService = showtimeService;
            _seatLockService = seatLockService;
            _context = context;
            _mapper = mapper;
            _batchShowtimeService = batchShowtimeService;
        }

        [HttpGet]
        public async Task<IActionResult> GetShowtimes([FromQuery] ShowtimeQueryParameters queryParams)
        {
            var result = await _showtimeService.GetPagedShowtimesAsync(queryParams, HttpContext.RequestAborted);
            return Ok(result);
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetShowtimeById(int id)
        {
            try
            {
                var result = await _showtimeService.GetShowtimeByIdAsync(id, HttpContext.RequestAborted);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
        }

        [HttpGet("movie/{movieId:int}")]
        public async Task<IActionResult> GetShowtimesByMovieId(int movieId)
        {
            var result = await _showtimeService.GetShowtimesByMovieIdAsync(movieId, HttpContext.RequestAborted);
            return Ok(result);
        }

        [HttpGet("cinema/{cinemaId:int}")]
        public async Task<IActionResult> GetShowtimesByCinemaId(int cinemaId)
        {
            var result = await _showtimeService.GetShowtimesByCinemaIdAsync(cinemaId, HttpContext.RequestAborted);
            return Ok(result);
        }

        [HttpPost]
        public async Task<IActionResult> CreateShowtime([FromBody] ShowtimeCreateDto createDto)
        {
            try
            {
                var result = await _showtimeService.CreateShowtimeAsync(createDto, HttpContext.RequestAborted);
                return CreatedAtAction(nameof(GetShowtimeById), new { id = result.Data.ShowtimeId }, result);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateShowtime(int id, [FromBody] ShowtimeUpdateDto updateDto)
        {
            try
            {
                var result = await _showtimeService.UpdateShowtimeAsync(id, updateDto, HttpContext.RequestAborted);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail<ShowtimeDto>(ex.Message));
            }
        }

        [HttpGet("{id:int}/seats")]
        public async Task<IActionResult> GetShowtimeSeats(int id)
        {
            try
            {
                var showtime = await _context.Showtimes.FirstOrDefaultAsync(s => s.ShowtimeId == id);
                if (showtime == null)
                {
                    return NotFound(ApiResponse.Fail<List<object>>($"Không tìm thấy suất chiếu ID {id}."));
                }

                var seats = await _context.Seats
                    .Include(s => s.SeatType)
                    .Where(s => s.HallId == showtime.HallId && !s.IsDeleted)
                    .ToListAsync();

                // Lấy các vé đã đặt thành công (Confirmed, Paid, CheckedIn) để bảo toàn chính xác giá trên hóa đơn gốc
                var bookedBookingSeats = await _context.BookingSeats
                    .Include(bs => bs.Booking)
                    .Where(bs => bs.Booking.ShowtimeId == id && (bs.Booking.BookingStatus == "Confirmed" || bs.Booking.BookingStatus == "Paid" || bs.Booking.BookingStatus == "CheckedIn"))
                    .OrderByDescending(bs => bs.Booking.CreatedAt)
                    .ToListAsync();

                var bookedSeatMap = bookedBookingSeats
                    .GroupBy(bs => bs.SeatId)
                    .ToDictionary(g => g.Key, g => g.First());

                var now = DateTime.UtcNow;
                var holdThreshold = now.AddMinutes(-10);
                var pendingBookingSeats = await _context.BookingSeats
                    .Include(bs => bs.Booking)
                    .Where(bs => bs.Booking.ShowtimeId == id && 
                                 bs.Booking.BookingStatus == "Pending" && 
                                 (bs.Booking.ExpiresAt != null ? bs.Booking.ExpiresAt > now : bs.Booking.CreatedAt >= holdThreshold))
                    .OrderByDescending(bs => bs.Booking.CreatedAt)
                    .ToListAsync();

                var pendingSeatMap = pendingBookingSeats
                    .GroupBy(ps => ps.SeatId)
                    .ToDictionary(g => g.Key, g => g.First());

                var lockedSeatIds = await _seatLockService.GetLockedSeatsAsync(id);

                var seatHoldOptions = HttpContext.RequestServices.GetService(typeof(Microsoft.Extensions.Options.IOptions<CinemaBooking.API.Models.SeatHoldPolicy.SeatHoldPolicyOptions>)) 
                    as Microsoft.Extensions.Options.IOptions<CinemaBooking.API.Models.SeatHoldPolicy.SeatHoldPolicyOptions>;
                var cooldownMinutes = seatHoldOptions?.Value?.SameSeatCooldownMinutes ?? 5;

                var cooldownSeatDict = new Dictionary<int, SeatHoldAttempt>();
                if (cooldownMinutes > 0)
                {
                    var cooldownThreshold = now.AddMinutes(-cooldownMinutes);
                    var activeCooldownAttempts = await _context.SeatHoldAttempts
                        .AsNoTracking()
                        .Where(a => a.ShowtimeId == id &&
                                    a.Status == "Expired" &&
                                    a.ReleaseReason != "CooldownReleased" &&
                                    a.ReleasedAt != null &&
                                    a.ReleasedAt > cooldownThreshold)
                        .ToListAsync();

                    foreach (var attempt in activeCooldownAttempts)
                    {
                        var sIds = attempt.SeatIds.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                                  .Select(s => int.TryParse(s.Trim(), out var sid) ? sid : (int?)null)
                                                  .Where(sid => sid.HasValue)
                                                  .Select(sid => sid!.Value);
                        foreach (var sid in sIds)
                        {
                            if (!cooldownSeatDict.ContainsKey(sid))
                            {
                                cooldownSeatDict[sid] = attempt;
                            }
                        }
                    }
                }

                var pricingService = HttpContext.RequestServices.GetService(typeof(IPricingService)) as IPricingService;

                // Cache giá tính cho các loại ghế trống để tối ưu hiệu năng
                var calculatedSeatTypePrices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

                var result = new List<object>();
                foreach (var seat in seats)
                {
                    string rowName = seat.SeatCode.Length > 0 ? seat.SeatCode.Substring(0, 1) : "";
                    int seatNumber = 0;
                    if (seat.SeatCode.Length > 1)
                    {
                        int.TryParse(seat.SeatCode.Substring(1), out seatNumber);
                    }

                    string status = "Available";
                    if (bookedSeatMap.ContainsKey(seat.SeatId))
                    {
                        status = "Booked";
                    }
                    else if (pendingSeatMap.ContainsKey(seat.SeatId))
                    {
                        status = "Locked";
                    }
                    else if (lockedSeatIds.Contains(seat.SeatId) || cooldownSeatDict.ContainsKey(seat.SeatId))
                    {
                        status = "Locked";
                    }

                    string? lockedBy = null;
                    string? lockedBySession = null;
                    long lockVersion = 0;
                    DateTime? seatExpiresAt = null;
                    if (status == "Locked")
                    {
                        var lockInfo = await _seatLockService.GetSeatLockInfoAsync(id, seat.SeatId);
                        if (lockInfo != null)
                        {
                            lockedBy = lockInfo.UserId;
                            lockedBySession = lockInfo.SessionId;
                            lockVersion = lockInfo.LockVersion;
                            seatExpiresAt = lockInfo.ExpiredAt;
                        }
                        else if (pendingSeatMap.TryGetValue(seat.SeatId, out var pendingSeatRecord))
                        {
                            lockedBy = pendingSeatRecord.Booking.UserId.ToString();
                            lockedBySession = $"booking:{pendingSeatRecord.BookingId}";
                            lockVersion = pendingSeatRecord.Booking.CreatedAt.Ticks;
                            seatExpiresAt = pendingSeatRecord.Booking.ExpiresAt;
                        }
                        else if (cooldownSeatDict.TryGetValue(seat.SeatId, out var cooldownAttempt))
                        {
                            lockedBy = cooldownAttempt.UserId.ToString();
                            lockedBySession = "cooldown";
                            lockVersion = cooldownAttempt.ReleasedAt?.Ticks ?? DateTime.UtcNow.Ticks;
                            seatExpiresAt = cooldownAttempt.ReleasedAt?.AddMinutes(cooldownMinutes);
                        }
                    }

                    decimal seatPrice = 0;
                    BookingSeat? bookedSeat = null;
                    if (status == "Booked" && bookedSeatMap.TryGetValue(seat.SeatId, out bookedSeat) && bookedSeat.UnitPrice > 0)
                    {
                        // Giữ nguyên giá vé gốc đã đặt trong hóa đơn của khách hàng,
                        // Admin tạo quy tắc giá vé mới sẽ KHÔNG được sửa tiền vào hóa đơn đã đặt.
                        seatPrice = bookedSeat.UnitPrice;
                    }
                    else if (status == "Locked" && pendingSeatMap.TryGetValue(seat.SeatId, out var pendingSeat) && pendingSeat.UnitPrice > 0)
                    {
                        // Giữ nguyên giá vé trong phiên khách đang chờ thanh toán
                        seatPrice = pendingSeat.UnitPrice;
                    }
                    else
                    {
                        // Đối với người đặt vé sau (ghế còn trống), tính giá theo quy tắc giá vé mới nhất của rạp
                        string seatTypeName = seat.SeatType?.TypeName ?? "Ghế thường";
                        if (!calculatedSeatTypePrices.TryGetValue(seatTypeName, out seatPrice))
                        {
                            if (pricingService != null)
                            {
                                var computeReq = new PricingComputeRequestDto
                                {
                                    SeatType = seatTypeName,
                                    SeatTypeId = seat.SeatTypeId,
                                    HallId = showtime.HallId,
                                    MovieId = showtime.MovieId,
                                    ShowtimeId = showtime.ShowtimeId
                                };
                                var computeRes = await pricingService.ComputePriceAsync(computeReq);
                                if (computeRes != null && computeRes.IsSuccess)
                                {
                                    seatPrice = computeRes.Data.FinalPrice;
                                }
                            }

                            if (seatPrice == 0)
                            {
                                seatPrice = showtime.InitialPrice ?? (showtime.IsPriceOverride == true && showtime.CustomPrice.HasValue ? showtime.CustomPrice.Value : (showtime.Price?.Value ?? 80000m));
                            }

                            // Đối với ghế đôi: 1 ghế đôi gồm 2 vị trí ngồi vật lý (2 ghế trong DB),
                            // giá tính bởi Pricing Engine là trọn gói cho cả cặp ghế đôi.
                            // Chia 2 cho từng ghế vật lý để khi khách chọn cả cặp, tổng tiền bằng đúng giá 1 ghế đôi.
                            if (PricingService.IsCoupleSeat(seatTypeName))
                            {
                                seatPrice = seatPrice / 2m;
                            }

                            calculatedSeatTypePrices[seatTypeName] = seatPrice;
                        }
                    }

                    result.Add(new
                    {
                        seatId = seat.SeatId,
                        hallId = seat.HallId,
                        rowName = rowName,
                        seatNumber = seatNumber,
                        seatCode = seat.SeatCode,
                        seatTypeName = seat.SeatType?.TypeName ?? "Ghế thường",
                        status = status,
                        lockedBy = lockedBy,
                        lockedBySession = lockedBySession,
                        lockVersion = lockVersion,
                        expiresAt = seatExpiresAt?.ToString("o"),
                        price = seatPrice,
                        bookingCode = bookedSeat?.Booking?.BookingCode ?? (pendingSeatMap.TryGetValue(seat.SeatId, out var psCode) ? psCode.Booking?.BookingCode : null),
                        bookingId = bookedSeat?.BookingId ?? (pendingSeatMap.TryGetValue(seat.SeatId, out var psId) ? psId.BookingId : null),
                        paidAmount = bookedSeat?.UnitPrice
                    });
                }

                return Ok(ApiResponse.Success(result));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail<List<object>>(ex.Message));
            }
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteShowtime(int id)
        {
            try
            {
                var result = await _showtimeService.DeleteShowtimeAsync(id, HttpContext.RequestAborted);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(ApiResponse.Fail<bool>(ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail<bool>(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail<bool>(ex.Message));
            }
        }

        [HttpPost("batch")]
        public async Task<IActionResult> CreateShowtimeBatch([FromBody] ShowtimeBatchRequestDto batchDto)
        {
            try
            {
                var result = await _batchShowtimeService.CreateShowtimeBatchAsync(batchDto, HttpContext.RequestAborted);
                if (!result.Success)
                {
                    return BadRequest(new ApiResponse<ShowtimeBatchResponseDto>
                    {
                        IsSuccess = false,
                        Data = result,
                        Message = "Không thể tạo loạt suất chiếu do có lỗi hoặc xung đột."
                    });
                }
                if (result.CreatedShowtimes == null || !result.CreatedShowtimes.Any())
                {
                    return Ok(new ApiResponse<ShowtimeBatchResponseDto>
                    {
                        IsSuccess = false,
                        Data = result,
                        Message = "Không có suất chiếu nào được tạo."
                    });
                }
                return Ok(ApiResponse.Success(result, "Tạo loạt suất chiếu thành công."));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail<ShowtimeBatchResponseDto>(ex.Message));
            }
        }

        [HttpPost("bulk")]
        public async Task<IActionResult> CreateBulkShowtimes([FromBody] ShowtimeBulkCreateDto bulkDto)
        {
            try
            {
                var result = await _showtimeService.CreateBulkShowtimesAsync(bulkDto, HttpContext.RequestAborted);
                return Ok(result);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail<string>(ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ApiResponse.Fail<string>(ex.Message));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail<string>(ex.Message));
            }
        }
    }
}
