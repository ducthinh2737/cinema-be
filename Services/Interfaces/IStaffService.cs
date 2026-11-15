using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CinemaBooking.API.DTOs.Staff;

namespace CinemaBooking.API.Services.Interfaces
{
    public interface IStaffService
    {
        Task<ApiResponse<StaffShiftResponseDto>> GetCurrentShiftAsync(int staffUserId, CancellationToken ct = default);
        Task<ApiResponse<StaffShiftResponseDto>> StartShiftAsync(int staffUserId, StaffShiftStartDto dto, CancellationToken ct = default);
        Task<ApiResponse<StaffShiftResponseDto>> EndShiftAsync(int staffUserId, StaffShiftEndDto dto, CancellationToken ct = default);
        Task<ApiResponse<List<StaffShiftResponseDto>>> GetShiftHistoryAsync(int? cinemaId, CancellationToken ct = default);
        Task<ApiResponse<StaffTicketPrintPayloadDto>> CreatePosOrderAsync(int staffUserId, StaffPosOrderDto dto, CancellationToken ct = default);
        Task<ApiResponse<StaffTicketPrintPayloadDto>> GetTicketPrintPayloadAsync(string codeOrId, bool isReprint = false, string? reprintReason = null, CancellationToken ct = default);
        Task<ApiResponse<StaffTicketPrintPayloadDto>> ChangeSeatAsync(int staffUserId, StaffChangeSeatDto dto, CancellationToken ct = default);
        Task<ApiResponse<bool>> DeliverCombosAsync(string codeOrId, CancellationToken ct = default);
    }
}
