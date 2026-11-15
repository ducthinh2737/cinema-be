namespace CinemaBooking.API.Models.Enums
{
    public enum GroupPaymentStatus
    {
        Unpaid,
        PartiallyPaid,
        Paid,
        Failed,
        RefundPending,
        RefundProcessing,
        Refunded
    }
}
