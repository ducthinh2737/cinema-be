using System;
using CinemaBooking.API.Models.Users;

namespace CinemaBooking.API.Models.Bookings
{
    public class GroupBookingPayment
    {
        public int Id { get; set; }

        public int GroupSaleRequestId { get; set; }
        public GroupSaleRequest? GroupSaleRequest { get; set; }

        public string PaymentCode { get; set; } = string.Empty;

        /// <summary>
        /// Deposit (Đặt cọc), Remaining (Thanh toán phần còn lại), Full (Thanh toán 100%), Refund (Hoàn tiền)
        /// </summary>
        public string PaymentType { get; set; } = "Deposit";

        public decimal Amount { get; set; }

        public string PaymentMethod { get; set; } = "VietQR";

        /// <summary>
        /// Pending, Paid, Failed, Cancelled, Refunded
        /// </summary>
        public string Status { get; set; } = "Pending";

        public string? QrImageUrl { get; set; }

        public string? TransferContent { get; set; }

        public string? TransactionReference { get; set; }

        public string? Notes { get; set; }

        public int? ConfirmedByUserId { get; set; }
        public User? ConfirmedByUser { get; set; }

        public DateTime? ConfirmedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
