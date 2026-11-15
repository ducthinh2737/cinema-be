using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace CinemaBooking.API.DTOs.GroupSales
{
    public class GroupBookingQuoteItemInputDto
    {
        public int? ComboId { get; set; }

        [Required(ErrorMessage = "Tên hạng mục không được để trống")]
        public string ItemName { get; set; } = string.Empty;

        [Range(1, 10000, ErrorMessage = "Số lượng phải lớn hơn 0")]
        public int Quantity { get; set; } = 1;

        [Range(0, 100000000, ErrorMessage = "Đơn giá không hợp lệ")]
        public decimal UnitPrice { get; set; }

        public string? Notes { get; set; }
    }

    public class GroupBookingQuoteRequestDto
    {
        [Required(ErrorMessage = "Đơn giá vé cơ bản là bắt buộc")]
        [Range(1000, 2000000, ErrorMessage = "Đơn giá vé không hợp lệ")]
        public decimal TicketUnitPrice { get; set; }

        [Required(ErrorMessage = "Số lượng vé là bắt buộc")]
        [Range(1, 2000, ErrorMessage = "Số lượng vé phải lớn hơn 0")]
        public int TicketQuantity { get; set; }

        [Range(0, 0.9, ErrorMessage = "Tỷ lệ chiết khấu phải từ 0% đến 90%")]
        public decimal DiscountRate { get; set; } = 0;

        [Range(0, 1000000000, ErrorMessage = "Phí dịch vụ bổ sung không hợp lệ")]
        public decimal ExtraServicesFee { get; set; } = 0;

        public decimal? CustomDepositAmount { get; set; }

        [Range(1, 336, ErrorMessage = "Thời hạn báo giá từ 1 đến 336 giờ")]
        public int QuotationValidityHours { get; set; } = 48;

        public string? QuotationTerms { get; set; }

        public string? StaffNotes { get; set; }

        public List<GroupBookingQuoteItemInputDto> Items { get; set; } = new();
    }

    public class GroupBookingQuoteApprovalDto
    {
        [Required]
        public bool Approved { get; set; }

        public string? Notes { get; set; }
    }

    public class GroupBookingCustomerConfirmDto
    {
        [Required]
        public bool Confirmed { get; set; }

        public string? RejectionReason { get; set; }
    }

    public class GroupBookingSeatAllocationDto
    {
        [Required(ErrorMessage = "Vui lòng chọn suất chiếu")]
        public int ShowtimeId { get; set; }

        [Required(ErrorMessage = "Vui lòng chọn danh sách ghế")]
        public List<int> SeatIds { get; set; } = new();
    }

    public class GroupBookingRecordPaymentDto
    {
        [Required(ErrorMessage = "Vui lòng chọn loại thanh toán (Deposit / Remaining / Full)")]
        public string PaymentType { get; set; } = "Deposit";

        [Required(ErrorMessage = "Vui lòng nhập số tiền thanh toán")]
        [Range(1000, 1000000000, ErrorMessage = "Số tiền thanh toán không hợp lệ")]
        public decimal Amount { get; set; }

        [Required(ErrorMessage = "Vui lòng chọn phương thức thanh toán")]
        public string PaymentMethod { get; set; } = "VietQR";

        public string? TransactionReference { get; set; }

        public string? Notes { get; set; }
    }

    public class GroupBookingStatsDto
    {
        public int TotalRequests { get; set; }
        public int SubmittedCount { get; set; }
        public int UnderReviewCount { get; set; }
        public int QuotedCount { get; set; }
        public int AwaitingCustomerConfirmationCount { get; set; }
        public int AwaitingPaymentCount { get; set; }
        public int ConfirmedCount { get; set; }
        public int InProgressCount { get; set; }
        public int CompletedCount { get; set; }
        public int RejectedCount { get; set; }
        public int CancelledCount { get; set; }
        public int ExpiredCount { get; set; }

        public decimal TotalRevenue { get; set; }
        public decimal TotalCollectedRevenue { get; set; }
        public decimal TotalPendingRevenue { get; set; }
        public decimal TotalComboRevenue { get; set; }

        public int TotalTicketsIssued { get; set; }
        public int TotalTicketsUsed { get; set; }
    }

    public class GroupBookingSettingsDto
    {
        public int MinTicketsStandard { get; set; } = 10;
        public int MinTicketsPrivate { get; set; } = 30;
        public decimal DefaultDepositRate { get; set; } = 0.3m;
        public decimal MaxDiscountRateStaff { get; set; } = 0.15m;
        public int DefaultQuotationValidityHours { get; set; } = 48;
        public int DefaultSeatHoldMinutes { get; set; } = 1440;
        public decimal StandardTicketPrice { get; set; } = 85000;
        public decimal PrivateScreeningBaseFee { get; set; } = 1500000;
    }

    public class HallSurveyResultDto
    {
        public int HallId { get; set; }
        public string HallName { get; set; } = string.Empty;
        public string HallTypeName { get; set; } = "2D";
        public int Capacity { get; set; }
        public int AvailableSeatCount { get; set; }
        public bool IsAvailable { get; set; }
        public string? ConflictReason { get; set; }
        public DateTime ProposedStartTime { get; set; }
        public DateTime ProposedEndTime { get; set; }
        public List<ExistingShowtimeSlotDto> ExistingShowtimes { get; set; } = new();
    }

    public class ExistingShowtimeSlotDto
    {
        public int ShowtimeId { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public string Status { get; set; } = "Active";
    }

    public class ProposeAlternativeDto
    {
        [Required(ErrorMessage = "Vui lòng chọn ngày đề xuất")]
        public DateTime ProposedDate { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập khung giờ đề xuất (VD: 14:00)")]
        public string ProposedTimeSlot { get; set; } = string.Empty;

        public int? ProposedHallId { get; set; }

        public List<int>? ProposedHallIds { get; set; }

        public string? Notes { get; set; }
    }

    public class AssignHallsDto
    {
        [Required(ErrorMessage = "Vui lòng chọn ít nhất một phòng chiếu")]
        public List<int> HallIds { get; set; } = new();
    }

    public class RefundProcessingDto
    {
        public decimal? RefundAmount { get; set; }

        public string? Notes { get; set; }

        public string? TransactionReference { get; set; }
    }

    public class GroupBookingConfirmRefundDto
    {
        public string? TransactionReference { get; set; }

        public string? Notes { get; set; }
    }

    public class GroupBookingRejectRefundDto
    {
        [Required(ErrorMessage = "Vui lòng nhập lý do từ chối hoàn tiền")]
        public string Reason { get; set; } = string.Empty;
    }

    public class GroupBookingFailRefundDto
    {
        [Required(ErrorMessage = "Vui lòng nhập nguyên nhân giao dịch hoàn tiền thất bại")]
        public string FailureReason { get; set; } = string.Empty;

        public string? TransactionReference { get; set; }
    }

    public class ChangeGroupStatusDto
    {
        [Required(ErrorMessage = "Trạng thái mới là bắt buộc")]
        public string Status { get; set; } = string.Empty;

        public string? Notes { get; set; }
    }

    public class GroupBookingCancelRefundRequestDto
    {
        [Required(ErrorMessage = "Vui lòng nhập lý do hủy đơn")]
        public string Reason { get; set; } = string.Empty;

        public string? BankName { get; set; }

        public string? BankAccountNumber { get; set; }

        public string? BankAccountName { get; set; }
    }

    public class GroupBookingRequestRescheduleDto
    {
        [Required(ErrorMessage = "Vui lòng chọn ngày chiếu mới")]
        public DateTime DesiredDate { get; set; }

        [Required(ErrorMessage = "Vui lòng chọn khung giờ mong muốn")]
        public string DesiredTimeSlot { get; set; } = string.Empty;

        [Required(ErrorMessage = "Vui lòng nhập lý do đổi lịch")]
        [StringLength(1000, MinimumLength = 3, ErrorMessage = "Lý do đổi lịch từ 3 đến 1000 ký tự")]
        public string Reason { get; set; } = string.Empty;
    }

    public class GroupBookingReviewRescheduleDto
    {
        public int? TargetShowtimeId { get; set; }
        public int? TargetHallId { get; set; }
        public List<int>? SeatIds { get; set; }
        public string? StaffNotes { get; set; }
    }

    public class GroupBookingRejectRescheduleDto
    {
        [Required(ErrorMessage = "Vui lòng nhập lý do từ chối")]
        public string Reason { get; set; } = string.Empty;
    }

    public class GroupBookingApproveRescheduleDto
    {
        public int? TargetShowtimeId { get; set; }
        public int? TargetHallId { get; set; }
        public List<int>? SeatIds { get; set; }
        public string? Notes { get; set; }
        public bool ForceApproveDifference { get; set; } = false;
    }
}

