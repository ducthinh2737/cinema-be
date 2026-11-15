using System;
using System.Collections.Generic;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Cinemas;
using CinemaBooking.API.Models.Users;
using CinemaBooking.API.Models.Bookings;

namespace CinemaBooking.API.Models.Bookings
{
    public class GroupSaleRequest
    {
        public int Id { get; set; }

        /// <summary>
        /// Mã định danh công khai (VD: GB-20261013-0001)
        /// </summary>
        public string RequestCode { get; set; } = string.Empty;

        /// <summary>
        /// Liên kết tài khoản khách hàng nếu đã đăng nhập
        /// </summary>
        public int? UserId { get; set; }
        public User? User { get; set; }

        public string FullName { get; set; } = string.Empty;

        public string PhoneNumber { get; set; } = string.Empty;

        public string? Email { get; set; }

        public string? CompanyName { get; set; }

        public int EstimatedTickets { get; set; } = 10;

        /// <summary>
        /// Suất chiếu mong muốn hoặc suất chiếu được chỉ định
        /// </summary>
        public int? ShowtimeId { get; set; }
        public Showtime? Showtime { get; set; }

        public int? CinemaId { get; set; }
        public Cinema? Cinema { get; set; }

        public string? MovieTitle { get; set; }

        public DateTime? DesiredDate { get; set; }

        public string? DesiredTimeSlot { get; set; }

        /// <summary>
        /// Nhu cầu tổ chức suất chiếu riêng / bao rạp
        /// </summary>
        public bool IsPrivateScreening { get; set; } = false;

        /// <summary>
        /// Nhu cầu đặt kèm combo bắp nước F&B
        /// </summary>
        public bool HasFandB { get; set; } = false;

        /// <summary>
        /// Nhu cầu xuất hóa đơn đỏ (VAT)
        /// </summary>
        public bool RequiresInvoice { get; set; } = false;

        public string? TaxNumber { get; set; }

        public string? CompanyAddress { get; set; }

        public string? InvoiceRecipientEmail { get; set; }

        public int? AssignedHallId { get; set; }
        public Hall? AssignedHall { get; set; }

        public string? AssignedHallIds { get; set; }

        public string? Notes { get; set; }

        /// <summary>
        /// Trạng thái yêu cầu:
        /// Submitted, UnderReview, Quoted, AwaitingCustomerConfirmation, AwaitingPayment, Confirmed, InProgress, Completed, Rejected, Cancelled, Expired
        /// </summary>
        public string Status { get; set; } = "Submitted";

        /// <summary>
        /// Trạng thái phê duyệt:
        /// NotRequired, Pending, Approved, Rejected
        /// </summary>
        public string ApprovalStatus { get; set; } = "NotRequired";

        /// <summary>
        /// Trạng thái thanh toán:
        /// Unpaid, PartiallyPaid, Paid, Failed, RefundPending, Refunded
        /// </summary>
        public string PaymentStatus { get; set; } = "Unpaid";

        /// <summary>
        /// Trạng thái phát hành vé:
        /// Unissued, Issued, PartiallyUsed, Used, Cancelled
        /// </summary>
        public string TicketStatus { get; set; } = "Unissued";

        // ==================== Khảo Sát & Đề Xuất Phòng/Giờ ====================
        public DateTime? ProposedDate { get; set; }
        public string? ProposedTimeSlot { get; set; }
        public int? ProposedHallId { get; set; }
        public Hall? ProposedHall { get; set; }
        public string? ProposedNotes { get; set; }

        // ==================== Báo Giá & Tài Chính ====================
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

        public decimal PaidAmount { get; set; } = 0;

        public decimal? RemainingAmount { get; set; }

        public DateTime? QuotationExpiresAt { get; set; }

        public string? QuotationTerms { get; set; }

        // ==================== Phê Duyệt Cấp Quản Lý ====================
        public bool RequiresManagerApproval { get; set; } = false;

        public int? ApprovedByUserId { get; set; }
        public User? ApprovedByUser { get; set; }

        public DateTime? ApprovedAt { get; set; }

        // ==================== Khách Hàng Phản Hồi ====================
        public DateTime? CustomerConfirmedAt { get; set; }

        public string? CustomerRejectionReason { get; set; }

        // ==================== Hủy & Hoàn Tiền ====================
        public string? CancellationReason { get; set; }
        public decimal? RefundAmount { get; set; }
        public string? RefundNotes { get; set; }
        public DateTime? RefundRequestedAt { get; set; }
        public string? RefundBankName { get; set; }
        public string? RefundBankAccountNumber { get; set; }
        public string? RefundBankAccountName { get; set; }

        // ==================== Đổi Lịch Chiếu (Reschedule) ====================
        /// <summary>
        /// Trạng thái yêu cầu đổi lịch: None, RescheduleRequested, RescheduleReviewing, ReschedulePendingPayment, RescheduleApproved, RescheduleRejected, RescheduleCancelled
        /// </summary>
        public string? RescheduleStatus { get; set; } = "None";
        public DateTime? RescheduleRequestedAt { get; set; }
        public DateTime? RescheduleDesiredDate { get; set; }
        public string? RescheduleDesiredTimeSlot { get; set; }
        public string? RescheduleReason { get; set; }
        public int? RescheduleTargetShowtimeId { get; set; }
        public Showtime? RescheduleTargetShowtime { get; set; }
        public int? RescheduleTargetHallId { get; set; }
        public Hall? RescheduleTargetHall { get; set; }
        public string? RescheduleAllocatedSeatIds { get; set; }
        public string? RescheduleAllocatedSeatNames { get; set; }
        public decimal? RescheduleOldPrice { get; set; }
        public decimal? RescheduleNewPrice { get; set; }
        public decimal? ReschedulePriceDifference { get; set; }
        public int? RescheduleReviewedByUserId { get; set; }
        public User? RescheduleReviewedByUser { get; set; }
        public DateTime? RescheduleReviewedAt { get; set; }
        public string? RescheduleStaffNotes { get; set; }
        public string? RescheduleRejectionReason { get; set; }
        public DateTime? RescheduleCompletedAt { get; set; }

        // ==================== Ghế & Vé Liên Kết ====================
        public string? AllocatedSeatIds { get; set; }

        public string? AllocatedSeatNames { get; set; }

        public int? ConfirmedBookingId { get; set; }
        public Booking? ConfirmedBooking { get; set; }

        // ==================== Nhân Sự & Nhật Ký ====================
        public string? StaffNotes { get; set; }

        public int? AssignedStaffId { get; set; }
        public User? AssignedStaff { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        // Collections
        public ICollection<GroupBookingItem> Items { get; set; } = new List<GroupBookingItem>();
        public ICollection<GroupBookingPayment> Payments { get; set; } = new List<GroupBookingPayment>();
        public ICollection<GroupBookingLog> Logs { get; set; } = new List<GroupBookingLog>();
    }
}
