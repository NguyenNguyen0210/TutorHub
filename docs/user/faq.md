# Frequently Asked Questions (FAQ)

[Docs Hub](../README.md) | [User Guide](user-guide.md)

### How long is a Booking reserved before payment?
A booking is held for **15 minutes** (`Holding`). If payment is not completed within 15 minutes, the booking expires automatically (`BookingTimeoutBackgroundService`) so you can create a new booking.

### What payment methods are supported?
You can pay for a booking directly via **VNPay** or using your **Student Wallet** `AvailableBalance`.

### When do tutors receive tuition after a lesson?
When a scheduled session's end time passes, it enters a **12-hour Grace Period** (`AwaitingPayout`). If the student does not report an issue or open a dispute within 12 hours, `AutoPayoutJob` automatically deducts the platform fee (default `10%`) and moves the net amount from `PendingBalance` to the tutor's `AvailableBalance`.

### How do disputes and refunds work?
During the review window, a participant can open a **Dispute** with evidence and responses. An Administrator reviews the case and chooses one of: full student refund, partial refund (pro-rata split between student and tutor), full release to tutor, or dismissal with no financial change.

### What is the minimum withdrawal amount?
The default minimum withdrawal amount is **50,000 VND** (`Withdrawal:MinAmount`). Ensure your payout bank details are saved before submitting a withdrawal request.

### Why was my Tutor service creation blocked?
Only tutors whose **Tutor Application** has been `Approved` by an Administrator can create and publish service packages.
