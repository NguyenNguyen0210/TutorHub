# User Guide

[Docs Hub](../README.md) | [FAQ](faq.md)

Sign in with your own TutorHub account. For local development, follow the [setup guide](../development/setup.md).

---

## 1. For Students
1. **Discover Tutors & Packages**: Browse tutors on `/` or service packages on `/services`, filter by category, subject, price range, and save favorites to your **Wishlist**.
2. **Book & Pay**:
   * Select a service package to create a **Booking** (held for **15 minutes**).
   * Complete payment via **VNPay** or your **Student Wallet** balance (you can top up your wallet beforehand).
3. **Attend Lessons & Track Progress**:
   * Once paid, your **Enrollment** becomes active and your tutor schedules individual **Sessions**.
   * View upcoming sessions, learning records, and chat 1-on-1 with your tutor in **Messages**.
4. **Post-Lesson Review & Disputes**:
   * After a session ends, a **12-hour Grace Period** begins before tuition is released to the tutor.
   * If an issue occurs, report it or open a **Dispute** with supporting evidence during the review window.
   * Leave a 1–5 star **Review** once sessions are completed.

## 2. For Tutors
1. **Apply to Teach**: Submit your tutor application with qualifications and subjects under **Become a Tutor** (`/tutor/application`).
2. **Publish Service Packages**: Once approved, create service packages (sessions count, duration, price, curriculum, cover image, optional MP4 demo video) and publish them.
3. **Schedule & Teach**: Schedule sessions (individually or in batch), write **Learning Records** after lessons, and reply to student reviews.
4. **Manage Earnings & Withdrawals**: Track `PendingBalance` (escrow) and `AvailableBalance` in **Tutor Wallet**, configure your payout bank account, and submit withdrawal requests.

## 3. For Administrators
* **People & Onboarding**: Review tutor applications (`Approve` / `Reject`) and manage user statuses (`Suspend`, `Reactivate`, `Ban`, `Unban`).
* **Moderation & Catalog**: Manage categories/subjects (with soft-delete & restore), force-unpublish non-compliant services, moderate reviews, and resolve trust reports.
* **Finance & Disputes**: Investigate disputes, preview pro-rata financial allocations, resolve refunds/payouts, process tutor/student withdrawals, confirm/reject manual top-ups, and inspect append-only **Audit Logs**.
