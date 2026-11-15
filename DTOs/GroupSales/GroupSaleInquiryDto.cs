using System;
using System.ComponentModel.DataAnnotations;

namespace CinemaBooking.API.DTOs.GroupSales
{
    public class GroupSaleInquiryDto
    {
        [Required(ErrorMessage = "Vui lòng nhập họ và tên người đại diện.")]
        [StringLength(100, ErrorMessage = "Họ tên không được vượt quá 100 ký tự.")]
        public string FullName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Vui lòng nhập số điện thoại.")]
        [Phone(ErrorMessage = "Số điện thoại không hợp lệ.")]
        public string PhoneNumber { get; set; } = string.Empty;

        [EmailAddress(ErrorMessage = "Email không hợp lệ.")]
        public string? Email { get; set; }

        public string? CompanyName { get; set; }

        [Range(1, 2000, ErrorMessage = "Số lượng vé đoàn phải lớn hơn 0.")]
        public int EstimatedTickets { get; set; } = 10;

        public int? ShowtimeId { get; set; }

        public int? CinemaId { get; set; }

        public int? MovieId { get; set; }

        public string? MovieTitle { get; set; }

        public DateTime? DesiredDate { get; set; }

        public string? DesiredTimeSlot { get; set; }

        /// <summary>
        /// Nhu cầu đặt suất chiếu riêng / bao rạp
        /// </summary>
        public bool IsPrivateScreening { get; set; } = false;

        /// <summary>
        /// Nhu cầu kèm combo bắp nước F&B
        /// </summary>
        public bool HasFandB { get; set; } = false;

        /// <summary>
        /// Nhu cầu xuất hóa đơn đỏ (VAT)
        /// </summary>
        public bool RequiresInvoice { get; set; } = false;

        public string? TaxNumber { get; set; }

        public string? CompanyAddress { get; set; }

        public string? InvoiceRecipientEmail { get; set; }

        public string? Notes { get; set; }
    }
}
