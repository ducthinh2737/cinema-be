using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CinemaBooking.API.DTOs.Common;
using CinemaBooking.API.DTOs.GroupSales;

namespace CinemaBooking.API.Services.Interfaces
{
    public interface IGroupBookingService
    {
        Task<ApiResponse<GroupBookingSettingsDto>> GetSettingsAsync(CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CreateInquiryAsync(GroupSaleInquiryDto dto, int? userId, CancellationToken ct = default);

        Task<ApiResponse<object>> GetInquiriesAdminAsync(
            string? status,
            string? paymentStatus,
            int? cinemaId,
            string? search,
            DateTime? fromDate,
            DateTime? toDate,
            int? assignedStaffId,
            string? approvalStatus,
            bool? isPrivateScreening,
            int page,
            int pageSize,
            CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> GetInquiryByIdAsync(int id, int? requestingUserId, bool isAdminOrStaff, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> TrackInquiryPublicAsync(string requestCode, string phoneOrEmail, CancellationToken ct = default);

        Task<ApiResponse<IEnumerable<GroupSaleResponseDto>>> GetUserInquiriesAsync(int userId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> AssignStaffAsync(int id, int staffId, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> SubmitQuotationAsync(int id, GroupBookingQuoteRequestDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ApproveQuotationAsync(int id, GroupBookingQuoteApprovalDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CustomerConfirmQuotationAsync(int id, GroupBookingCustomerConfirmDto dto, int? userId, string? phoneOrEmail, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> AllocateSeatsAsync(int id, GroupBookingSeatAllocationDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupBookingPaymentDto>> CreateVietQRPaymentAsync(int id, string paymentType, decimal? customAmount, int? currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ConfirmPaymentAsync(int id, int paymentId, string? transactionRef, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> IssueTicketsAsync(int id, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CheckInTicketAsync(int id, string? codeOrId, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CompleteBookingAsync(int id, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CancelBookingAsync(int id, string? reason, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> UpdateStatusWithGuardAsync(int id, string newStatus, string? notes, int currentUserId, string userRole, CancellationToken ct = default);

        Task<ApiResponse<List<HallSurveyResultDto>>> SurveyHallsAsync(int cinemaId, DateTime desiredDate, string? desiredTimeSlot, int? movieId, int estimatedTickets, int? durationMinutes = null, int? requestId = null, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ProposeAlternativeAsync(int id, ProposeAlternativeDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ProcessRefundAsync(int id, RefundProcessingDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ApproveRefundAsync(int id, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> RejectRefundAsync(int id, GroupBookingRejectRefundDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ConfirmRefundAsync(int id, GroupBookingConfirmRefundDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> FailRefundAsync(int id, GroupBookingFailRefundDto dto, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> RequestCancellationRefundAsync(
            int id,
            GroupBookingCancelRefundRequestDto dto,
            int? currentUserId,
            string? contact,
            bool isAdminOrStaff,
            CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> AssignHallsAsync(int id, List<int> hallIds, int currentUserId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CreatePrivateShowtimeAndConfirmAsync(int id, int currentUserId, int? hallId = null, string? hallIds = null, CancellationToken ct = default);

        Task<ApiResponse<GroupBookingStatsDto>> GetStatsAsync(DateTime? fromDate, DateTime? toDate, int? cinemaId, CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> RequestRescheduleAsync(
            int id,
            GroupBookingRequestRescheduleDto dto,
            int? userId,
            string? contact,
            bool isAdminOrStaff,
            CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> CancelRescheduleRequestAsync(
            int id,
            int? userId,
            string? contact,
            bool isAdminOrStaff,
            CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ReviewRescheduleAsync(
            int id,
            GroupBookingReviewRescheduleDto dto,
            int currentUserId,
            CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> RejectRescheduleAsync(
            int id,
            GroupBookingRejectRescheduleDto dto,
            int currentUserId,
            CancellationToken ct = default);

        Task<ApiResponse<GroupSaleResponseDto>> ApproveRescheduleAsync(
            int id,
            GroupBookingApproveRescheduleDto dto,
            int currentUserId,
            CancellationToken ct = default);
    }
}
