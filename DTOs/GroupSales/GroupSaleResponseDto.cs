using System;
using System.Collections.Generic;

namespace CinemaBooking.API.DTOs.GroupSales
{
    public class AssignedHallSummaryDto
    {
        public int HallId { get; set; }
        public string HallName { get; set; } = string.Empty;
        public string HallTypeName { get; set; } = "2D";
        public int Capacity { get; set; }
    }

    public class GroupBookingItemDto
    {
        public int Id { get; set; }
        public int? ComboId { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalPrice { get; set; }
        public string? Notes { get; set; }
    }

    public class GroupBookingPaymentDto
    {
        public int Id { get; set; }
        public string PaymentCode { get; set; } = string.Empty;
        public string PaymentType { get; set; } = "Deposit";
        public decimal Amount { get; set; }
        public string PaymentMethod { get; set; } = "VietQR";
        public string Status { get; set; } = "Pending";
        public string? QrImageUrl { get; set; }
        public string? TransferContent { get; set; }
        public string? TransactionReference { get; set; }
        public string? Notes { get; set; }
        public string? ConfirmedByName { get; set; }
        public DateTime? ConfirmedAt { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class GroupBookingLogDto
    {
        public int Id { get; set; }
        public string Action { get; set; } = string.Empty;
        public string? PreviousStatus { get; set; }
        public string? NewStatus { get; set; }
        public string? Notes { get; set; }
        public string? UserName { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class GroupSaleResponseDto
    {
        public int Id { get; set; }
        public string RequestCode { get; set; } = string.Empty;
        public int? UserId { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? CompanyName { get; set; }
        public int EstimatedTickets { get; set; }

        public int? ShowtimeId { get; set; }
        public int? CinemaId { get; set; }
        public string? CinemaName { get; set; }
        public string? HallName { get; set; }
        public DateTime? ShowtimeStartTime { get; set; }
        public DateTime? DesiredDate { get; set; }
        public string? DesiredTimeSlot { get; set; }

        public bool IsPrivateScreening { get; set; }
        public bool HasFandB { get; set; }
        public bool RequiresInvoice { get; set; }
        public string? TaxNumber { get; set; }
        public string? CompanyAddress { get; set; }
        public string? InvoiceRecipientEmail { get; set; }

        public int? AssignedHallId { get; set; }
        public string? AssignedHallName { get; set; }
        public int? AssignedHallCapacity { get; set; }
        public string? AssignedHallIds { get; set; }
        public List<AssignedHallSummaryDto> AssignedHalls { get; set; } = new();
        public int TotalAssignedCapacity { get; set; }

        public string? MovieTitle { get; set; }
        public string? Notes { get; set; }

        public string Status { get; set; } = "Submitted";
        public string ApprovalStatus { get; set; } = "NotRequired";
        public string PaymentStatus { get; set; } = "Unpaid";
        public string TicketStatus { get; set; } = "Unissued";

        // Khảo sát & Đề xuất phòng/giờ
        public DateTime? ProposedDate { get; set; }
        public string? ProposedTimeSlot { get; set; }
        public int? ProposedHallId { get; set; }
        public string? ProposedHallName { get; set; }
        public string? ProposedNotes { get; set; }

        // Báo giá
        public decimal? TicketUnitPrice { get; set; }
        public int? TicketQuantity { get; set; }
        public decimal? TicketSubtotal { get; set; }
        public decimal? ComboSubtotal { get; set; }
        public decimal? ExtraServicesFee { get; set; }
        public decimal? DiscountRate { get; set; }
        public decimal? DiscountAmount { get; set; }
        public decimal? QuotedPrice { get; set; }
        public decimal? TotalAmount { get; set; }
        public decimal? DepositAmount { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal? RemainingAmount { get; set; }
        public DateTime? QuotationExpiresAt { get; set; }
        public string? QuotationTerms { get; set; }

        // Phê duyệt
        public bool RequiresManagerApproval { get; set; }
        public int? ApprovedByUserId { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedAt { get; set; }

        // Khách xác nhận
        public DateTime? CustomerConfirmedAt { get; set; }
        public string? CustomerRejectionReason { get; set; }

        // Hủy & Hoàn tiền
        public string? CancellationReason { get; set; }
        public decimal? RefundAmount { get; set; }
        public string? RefundNotes { get; set; }
        public DateTime? DepositPaidAt { get; set; }
        public DateTime? RefundEligibilityExpiresAt { get; set; }
        public bool IsEligibleForRefund { get; set; }
        public DateTime? RefundRequestedAt { get; set; }
        public string? RefundBankName { get; set; }
        public string? RefundBankAccountNumber { get; set; }
        public string? RefundBankAccountName { get; set; }
        public string? OriginalPaymentCode { get; set; }
        public string? OriginalTransactionReference { get; set; }
        public decimal? OriginalPaymentAmount { get; set; }
        public DateTime? OriginalPaymentConfirmedAt { get; set; }
        public DateTime? RefundProcessedAt { get; set; }
        public string? RefundProcessedByName { get; set; }
        public string? RefundTransactionReference { get; set; }
        public DateTime? RefundProcessingDeadline { get; set; }
        public string? RefundStatus { get; set; }
        public string? RefundFailureReason { get; set; }

        // Đổi Lịch Chiếu (Reschedule)
        public string? RescheduleStatus { get; set; } = "None";
        public DateTime? RescheduleRequestedAt { get; set; }
        public DateTime? RescheduleDesiredDate { get; set; }
        public string? RescheduleDesiredTimeSlot { get; set; }
        public string? RescheduleReason { get; set; }
        public int? RescheduleTargetShowtimeId { get; set; }
        public DateTime? RescheduleTargetShowtimeTime { get; set; }
        public int? RescheduleTargetHallId { get; set; }
        public string? RescheduleTargetHallName { get; set; }
        public string? RescheduleAllocatedSeatIds { get; set; }
        public string? RescheduleAllocatedSeatNames { get; set; }
        public decimal? RescheduleOldPrice { get; set; }
        public decimal? RescheduleNewPrice { get; set; }
        public decimal? ReschedulePriceDifference { get; set; }
        public int? RescheduleReviewedByUserId { get; set; }
        public string? RescheduleReviewedByName { get; set; }
        public DateTime? RescheduleReviewedAt { get; set; }
        public string? RescheduleStaffNotes { get; set; }
        public string? RescheduleRejectionReason { get; set; }
        public DateTime? RescheduleCompletedAt { get; set; }

        // Ghế & Vé
        public string? AllocatedSeatIds { get; set; }
        public string? AllocatedSeatNames { get; set; }
        public int? ConfirmedBookingId { get; set; }
        public string? ConfirmedBookingCode { get; set; }
        public string? QRCodeUrl { get; set; }

        public string? StaffNotes { get; set; }
        public int? AssignedStaffId { get; set; }
        public string? AssignedStaffName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }

        // Danh sách quan hệ
        public List<GroupBookingItemDto> Items { get; set; } = new();
        public List<GroupBookingPaymentDto> Payments { get; set; } = new();
        public List<GroupBookingLogDto> Logs { get; set; } = new();
    }
}
