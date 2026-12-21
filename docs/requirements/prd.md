# TutorHub — Product Requirements Document (PRD)

**Version:** 1.5<br>
**Status:** Business baseline with current implementation notes (2026-10-27)<br>
**Product:** TutorHub<br>
**Document Type:** Product Requirements Document

## Changelog v1.0 → v1.5 (owner-approved implementation deltas)

| # | Area | Delta |
|---|---|---|
| 1 | Checkout | Booking entity made explicit: `Holding` (15m) → `Pending`; `ServiceId` nullable for CustomAgreement path (hidden `Unpublished` snapshot Service) — REMOVED v1.3, ServiceId required. **v1.5: post-payment state is `Paid`; `Pending` booking status removed.** |
| 2 | Enrollment | `Pending → Active` activation step made explicit (was implied) |
| 3 | Custom Agreement | Status machine + `ExpiresAt` + `Booking.CustomAgreementId` linkage documented — REMOVED v1.3 |
| 4 | Trial | Implemented as `Service.TrialLessonUrl` (external URL), no TrialLesson entity |
| 5 | No-show | Strikes: rolling 30-day window, 2+ strikes + latest < 7 days freezes new bookings; silence never judged. **v1.5: attendance outcome/strike flow is not implemented; see #14.** |
| 6 | Dispute | Fast-track template (pre-release, one-sided Attended + > 3d silence + ≥ 1 evidence); filing needs Description ≥ 20 chars; financial resolve needs ≥ 1 evidence. **v1.5: fast-track removed; see #18.** |
| 7 | Cancellation | Single-session cancel gate (no finance) vs enrollment pro-rata cancel distinguished |
| 8 | Fees | Historical v1.1 versioning decision retired; current Enrollment snapshots `PlatformFeeRate` from configuration at activation. |
| 9 | Events | Historical `PlatformSettingChanged` proposal retired; chat messages are handled directly via SignalR. |
| 10 | Student Wallet | Ví Học Viên (`StudentWallet`): nạp tiền tự động 24/7 qua Cổng thanh toán VNPay, hoàn tiền tự động ghi có ngay vào ví, rút tiền tối thiểu 50.000 VNĐ, quản trị Admin đối soát/xử lý rút, bảo vệ sổ cái bất biến `StudentWalletTransaction`. **v1.5: ví là phương thức chính, VNPay trực tiếp vẫn được hỗ trợ tại checkout.** |
| 11 | Custom Agreement removal | Xóa hẳn Custom Agreement (owner decision: không cần thiết). Booking chỉ còn Service-only (`ServiceId` required). Xóa `CustomAgreement` entity, `AgreementsController`, `CustomOfferCreated/Accepted` events. |
| 12 | 12h-grace dispute rule | Dispute chỉ pre-release trong 12h grace; quá hạn = chấp nhận, khỏi kiện. Xóa post-release `BalanceHold`/`FeeReversal`/`DisputeSettlementCalculator`. |
| 13 | Implementation sync (2026-10-20) | Đối chiếu PRD với code hiện tại: Booking `Holding → Paid`; bỏ trạng thái Booking `Pending`. |
| 14 | Grace period replaces attendance | Bỏ luồng Student + Tutor cùng xác nhận Attendance và no-show strikes. Sau khi buổi kết thúc, hệ thống mở **12h grace**; Student có thể báo sự cố trong cửa sổ này. Không báo = chấp nhận, payout tự động release. |
| 15 | Scheduling notice | `Scheduling:MinimumNoticeHours` mặc định **2 giờ** (trước đây tài liệu ghi 24h). |
| 16 | Withdrawal status | Trạng thái khởi tạo của withdrawal là `Pending` (không phải `Requested`). |
| 17 | Service lifecycle | Thêm trạng thái `Paused` (tạm dừng, có thể resume về `Published`). |
| 18 | Dispute scope | Chỉ dispute **pre-release** trong 12h grace. Fast-track và post-release dispute/clawback đã bị xóa. |
| 19 | Payment methods | Checkout hỗ trợ **Student Wallet** hoặc **VNPay trực tiếp**; cả hai đều dẫn tới Booking `Paid` + Enrollment `Active`. Không bắt buộc 100% ví. |
| 20 | Grace duration config | Grace period hiện **fixed 12h** trong `AutoPayoutJob`; Admin configuration là deferred, chưa implement. Key legacy `VerificationWindowHours` không được đọc. |

---

# 1. Product Definition

## 1.1. Product Overview

TutorHub là một marketplace kết nối **Student** với **Tutor**, cho phép Student tìm kiếm, đánh giá và lựa chọn dịch vụ học tập phù hợp từ Tutor.

Khác với mô hình "đặt từng buổi học", TutorHub tập trung vào **service/package-based learning**:

> Tutor cung cấp một dịch vụ học tập với phạm vi, giá, số lượng session và điều kiện rõ ràng. Student lựa chọn dịch vụ, thanh toán thông qua TutorHub và sau đó tham gia các Session thuộc Enrollment.

TutorHub đóng vai trò trung gian đảm bảo:

* Discovery.
* Communication.
* Payment protection.
* Session tracking.
* Post-session grace period & issue reporting.
* Tutor earnings.
* Refund.
* Review.
* Dispute resolution.
* Trust & Safety.

---

## 1.2. Problem Statement

Student hiện gặp khó khăn trong việc:

* Tìm Tutor phù hợp.
* Hiểu Tutor cung cấp dịch vụ gì.
* So sánh các lựa chọn.
* Biết trước phạm vi và chi phí học tập.
* Quản lý lịch học.
* Theo dõi lịch sử học.
* Đảm bảo quyền lợi khi Tutor không thể tiếp tục.
* Có cơ chế xử lý khi xảy ra tranh chấp.

Tutor gặp khó khăn trong việc:

* Present dịch vụ học tập.
* Tìm Student.
* Quản lý Enrollment.
* Quản lý Session.
* Theo dõi buổi học và xử lý sự cố sau buổi.
* Theo dõi earnings.
* Nhận payment một cách có hệ thống.
* Xây dựng reputation.

TutorHub giải quyết vấn đề bằng cách cung cấp một **end-to-end tutoring marketplace**.

---

# 2. Product Goals

## 2.1. Primary Goals

TutorHub phải cho phép:

1. Student discover Tutor và Service.
2. Student xem Trial Lesson trước khi quyết định.
3. Student trao đổi với Tutor.
4. Student mua Standard Service.
5. Student thanh toán thông qua platform.
6. Enrollment được quản lý xuyên suốt lifecycle.
7. Sessions được tạo và quản lý theo Enrollment.
8. Sau mỗi Session, hệ thống mở 12h grace để Student báo sự cố; không báo = chấp nhận.
9. Tutor nhận earning tự động sau khi hết grace period mà không có sự cố.
10. Student có thể review experience.
11. Có cơ chế Cancellation, Refund và Dispute.
12. Admin có thể govern marketplace và xử lý exceptional cases.

---

# 3. Actors

TutorHub có ba actor chính.

## 3.1. Student

Student có thể:

* Browse marketplace.
* Search/filter Tutor và Service.
* View Tutor profile.
* View Service.
* View Trial Lesson.
* Message Tutor.
* Accept Standard Service.
* Make payment.
* Manage Enrollment.
* View Schedule.
* Participate in Session.
* Report a session issue within the 12h grace period.
* View Learning Record.
* Cancel Enrollment theo policy.
* Request/participate in Dispute (pre-release only).
* Leave Review.
* Report/Block Tutor.

---

## 3.2. Tutor

Tutor phải đăng ký Tutor role và chờ Admin approval.

Tutor có thể sau khi được approve:

* Manage Tutor Profile.
* Create Service.
* Publish Service.
* Provide Trial Lesson.
* Receive Student inquiries.
* Message Student.
* Manage Enrollment.
* Propose/manage Schedule.
* Conduct Sessions.
* Respond to a student issue/dispute (pre-release).
* Create Learning Record.
* Receive Session Earnings.
* Withdraw available balance.
* Reply to Reviews.
* Report/Block users.

---

## 3.3. Admin

Admin chịu trách nhiệm:

* Tutor approval.
* User management.
* Marketplace governance.
* Service moderation.
* Enrollment oversight.
* Refund management.
* Withdrawal oversight.
* Dispute resolution.
* Report & Trust/Safety.
* Review moderation.
* Platform configuration.
* Audit.

Admin không tham gia trực tiếp vào việc dạy học.

---

# 4. Student Journey

## 4.1. Discovery

Student có thể:

* Search Tutor.
* Search Service.
* Filter theo các marketplace criteria.
* Xem Tutor Profile.
* Xem Service details.
* Xem Trial Lesson.

Student có thể đánh giá:

* Tutor profile.
* Experience.
* Teaching information.
* Service scope.
* Price.
* Number of Sessions.
* Schedule information.
* Trial Lesson.

---

## 4.2. Trial Lesson

Tutor có thể public Trial Lesson để Student xem trước.

Trial Lesson:

* Không phải Trial Session.
* Không tạo Enrollment.
* Không tạo Payment.
* Không tạo earning.

Mục đích của Trial Lesson là giúp Student đánh giá:

> "Tutor này có phù hợp với mình không?"

---

## 4.3. Decision

Sau khi xem Service/Trial Lesson, Student mua Standard Service:

```text
View Service
→ Accept
→ Pay
```

---

# 5. Tutor Journey

## 5.1. Tutor Registration

User đăng ký Tutor role.

Status:

```text
Pending
```

Admin review application.

```text
Pending
├── Approved
└── Rejected
```

Tutor chỉ được cung cấp Service trên marketplace sau khi được approve.

---

## 5.2. Service Creation

Tutor tạo Service bao gồm các thông tin cần thiết để Student hiểu:

* Service description.
* Learning scope.
* Expected outcome.
* Number of Sessions.
* Session duration.
* Price.
* Schedule information.
* Trial Lesson.

Service có thể được publish sau khi pass platform validation.

Admin không cần manually approve từng Service.

---

## 5.3. Student Interaction

Tutor có thể:

* Receive inquiries.
* Chat với Student.
* Answer questions.

---

## 5.4. Enrollment

Sau khi Student accept và payment thành công:

```text
Service
→ Booking (Holding 15m → Paid)
→ Enrollment (Pending → Active)
→ N Sessions
```

### v1.5: Booking checkout (synced with code)

- Accept tạo **Booking** `Holding` với `HoldingExpiresAt = now + 15 phút`; quá hạn không pay → Booking `Expired`, không sinh Enrollment.
- Thanh toán thành công (Student Wallet hoặc VNPay) → Booking `Paid`; không còn trạng thái Booking `Pending`.
- Booking bắt buộc tham chiếu `ServiceId` (Service-only, v1.3 xóa Custom Agreement).

Tutor bắt đầu thực hiện Service.

---

## 5.5. Session Delivery

Tutor:

* Dạy Session.
* Theo dõi nội dung học.
* Tạo Learning Record.
* Phản hồi nếu Student báo sự cố trong 12h grace.

---

## 5.6. Earnings

Sau khi Session kết thúc và hết 12h grace mà không có sự cố:

```text
Session Ends
→ 12h Grace Period
→ Session Completed
→ Session Earning Released
→ Tutor Available Balance
```

Tutor có thể withdraw available balance theo platform policy.

---

# 6. Admin Journey

Admin operational flow:

```text
Application
→ Review
→ Decision
→ Governance
→ Intervention when necessary
→ Audit
```

Admin chủ yếu xử lý:

* Pending Tutor applications.
* Reports.
* Disputes.
* Financial exceptions.
* Trust & Safety issues.
* Marketplace violations.
* Withdrawal issues.

Admin không cần can thiệp vào các flow bình thường.

---

# 7. Core Business Rules

## 7.1. Platform Payment

Các giao dịch phát sinh từ TutorHub phải đi qua TutorHub.

Student và Tutor không được cố ý bypass platform payment cho transaction bắt nguồn từ TutorHub.

---

## 7.2. Service-based Learning

TutorHub bán **Service**, không bán từng Session độc lập.

Enrollment đại diện cho một learning commitment giữa Student và Tutor.

---

## 7.3. Enrollment Pricing

Giá của Enrollment được xác định khi Student accept và payment thành công.

Thay đổi giá Service sau đó không ảnh hưởng Enrollment hiện tại.

---

## 7.4. Session Value

Enrollment có:

```text
Total Enrollment Price
```

Giá trị được phân bổ cho các Session.

Tổng giá trị Session phải luôn bằng Total Enrollment Price.

Nếu phát sinh rounding:

> Remainder được phân bổ vào Session cuối.

---

## 7.5. Earnings

Tutor không nhận toàn bộ Enrollment money ngay lập tức.

Platform giữ tiền và release earnings theo Session.

```text
Enrollment Payment
→ Platform Holding
→ Session Completed
→ Tutor Earning
→ Tutor Balance
```

---

## 7.6. Post-session Grace Period (thay thế Attendance)

Không còn luồng Student và Tutor cùng xác nhận Attendance.

```text
Session Ends
→ Grace Period 12h
→ Student reports an issue?
   ├── Không → Auto-complete + release payout
   └── Có    → Payout frozen + Dispute
```

- Chỉ **Student** được báo sự cố cho buổi học trong grace period.
- Không báo trong 12h = mặc nhiên chấp nhận buổi học; payout tự động release.
- Buổi đã release không thể mở dispute hay thu hồi tiền.
- No-show không còn là một Attendance Outcome trong implementation hiện tại; nếu Tutor không dạy, Student báo sự cố trong grace để Admin xử lý.

---

## 7.7. Financial Integrity

Historical financial transactions không được silently modified hoặc deleted.

Financial correction phải được tạo thành explicit adjustment và có reason + audit.

---

# 8. Cancellation, Refund & Dispute Policy

## 8.1. Student Cancellation

Student có thể cancel theo Cancellation Policy.

Financial consequence phụ thuộc:

* Timing.
* Session status.
* Service policy.
* Applicable platform rules.

---

## 8.2. Tutor Cannot Continue

Nếu Tutor không thể tiếp tục Service:

```text
Enrollment
→ Cancelled
→ Refund unused portion
```

TutorHub **không tự động transfer Student sang Tutor khác**.

Student có thể tự tìm Tutor mới thông qua marketplace.

---

## 8.3. Tutor No-show / Buổi học không được dạy

Nếu Tutor không xuất hiện hoặc buổi học không diễn ra như cam kết:

* Student báo sự cố trong **12h grace** kể từ khi buổi học kết thúc.
* Payout của buổi bị freeze cho đến khi Admin resolve.
* Tutor không nhận earning nếu Admin xác định buổi học không được delivery.
* Makeup Session có thể được sử dụng nếu hai bên thống nhất ngoài hệ thống; hệ thống hiện không có entity Makeup riêng.

Nếu Tutor không thể tiếp tục toàn bộ Service:

> Enrollment được xử lý theo Tutor Cannot Continue policy.

---

## 8.4. Dispute

Dispute có thể phát sinh từ:

* Session delivery / buổi học không diễn ra như cam kết.
* Chất lượng hoặc nội dung buổi học.
* Financial issue.
* Service issue.

Cancellation không phải dispute reason trong implementation hiện tại: buổi đã `Cancelled` không còn `AwaitingPayout`, nên được xử lý qua cancellation/refund flow thay vì mở dispute.

Flow:

```text
Issue (within 12h grace)
→ Dispute
→ Escrow Payout Frozen
→ Admin Investigation
→ Resolution
```

### v1.1: anti-spam

- Mở dispute cần `Description` từ 20 đến 2000 ký tự; resolve có tiền cần ≥ 1 evidence (bác đơn không tiền được miễn).
- Mỗi Session chỉ có một dispute đang active.

### v1.4/v1.5: 12h-grace rule (owner decision)

- Dispute chỉ tồn tại **pre-release** trong 12h grace của buổi học. Quá hạn không report = mặc nhiên chấp nhận, tiền tự động về tutor, buổi đã giải ngân không thể khiếu nại. Bỏ toàn bộ post-release balance hold / fee-reversal.
- **Fast-track đã bị xóa** cùng post-release dispute. Admin resolve qua luồng `AdminResolveDispute` thông thường.

---

## 8.5. Refund

Refund có thể được trigger bởi:

* Cancellation policy.
* Tutor cannot continue.
* Dispute resolution.
* Platform/payment issue.

Refund phải có financial record và audit trail.

---

# 9. Domain Concepts & Lifecycle

## 9.1. Service

Service là offering của Tutor.

```text
Draft
→ Published ⇄ Paused
→ Unpublished
```

`Paused` là trạng thái tạm ẩn Service khỏi marketplace nhưng có thể resume về `Published`. `Unpublished` là ẩn hẳn.

---

## 9.2. Custom Agreement — REMOVED (v1.3)

> Đã xóa hẳn theo quyết định owner (không cần thiết).
> Mọi giao dịch chỉ đi qua Standard Service. Không còn flow Chat → Agreement → Checkout.

---

## 9.3. Enrollment

Lifecycle:

```text
Pending
→ Active
→ Completed
```

hoặc:

```text
Pending / Active
→ Cancelled
```

`Completed` nghĩa là Service lifecycle kết thúc bình thường. Điều kiện thực tế: **tất cả Sessions đã terminal**
(`Completed` hoặc `Cancelled`) **và có ít nhất một Session `Completed`**. Enrollment toàn bộ `Cancelled` vẫn ở
`Active` và phải được terminate qua luồng cancellation.

`Cancelled` nghĩa là Service lifecycle bị terminate trước thời hạn.

---

## 9.4. Session

Session đại diện cho một lần delivery của Service.

Session có lifecycle riêng:

```text
Unscheduled
→ Scheduled
→ AwaitingPayout (12h grace)
→ Completed
```

hoặc `Scheduled/Unscheduled → Cancelled`.

Session chứa:

* Schedule.
* Grace period (`GracePeriodStartedAt`, `GracePeriodEndsAt`).
* Issue report / dispute reference.
* Learning Record content.
* Financial outcome (`SessionPrice`, `IsPayoutReleased`).

No-show không phải Session status.

---

## 9.5. Learning Record

Learning Record là educational record riêng.

Tutor tạo Learning Record.

Student có quyền xem nhưng không trực tiếp sửa.

Learning Record không quyết định việc release earning.

### v1.1

- Write-once cho Session `Completed` (một bản mỗi Session, `Content ≤ 2000`); sai thì Admin xóa theo mẫu moderation rồi ghi lại. Không có Learning Record entity riêng rẽ ngoài Session.

---

## 9.6. Grace Period & Issue Report

Sau khi Session kết thúc, hệ thống mở **12h grace period**. Trong cửa sổ này:

* Student có thể report issue cho Session.
* Report hợp lệ sẽ freeze payout và tạo Dispute.
* Không có report → AutoPayoutJob chuyển Session sang `Completed` và release earning.

Không còn AttendanceConflict hay AttendanceVerification.

---

# 10. Marketplace & Discovery

## 10.1. Marketplace

Student có thể khám phá:

* Tutors.
* Services.

Discovery dựa trên các thông tin mà Tutor cung cấp.

---

## 10.2. Tutor Profile

Tutor Profile giúp Student đánh giá:

* Identity/profile information.
* Teaching background.
* Experience.
* Qualifications.
* Teaching style/information.
* Reviews.
* Services.

---

## 10.3. Service Detail

Service phải giúp Student hiểu:

* Tutor cung cấp gì.
* Học cái gì.
* Học trong bao lâu.
* Có bao nhiêu Session.
* Giá bao nhiêu.
* Điều kiện như thế nào.

---

## 10.4. Trial Lesson

Trial Lesson có thể public và được Student xem trước.

Trial Lesson không tạo Trial Enrollment hoặc Trial Session.

### v1.1

- Triển khai là `Service.TrialLessonUrl` (URL ngoài, optional); không có TrialLesson entity/table.

---

# 11. Learning & Session Management

## 11.1. Session Generation

Sau khi Enrollment Active, các Session thuộc Service được xác định dựa trên Enrollment terms và Schedule.

---

## 11.2. Schedule (v1.3: tutor-direct)

Tutor xếp/đổi lịch trực tiếp (đơn + batch atomic); lịch mới có hiệu lực ngay, Student xem read-only và được thông báo. Cả Student và Tutor có thể hủy một Session theo policy.

Mọi lịch mới/đổi (kể cả hủy `Scheduled`) tuân thủ báo trước tối thiểu **2 giờ** (`Scheduling:MinimumNoticeHours`, default 2); `Unscheduled` được xếp dần, không bắt buộc xếp hết một lần.

---

## 11.3. Session Completion

Sau khi Session diễn ra:

```text
Session Ends
→ 12h Grace Period
→ Không có issue report
→ AutoComplete
→ Session Completed
→ Payout Released
```

Nếu Student report issue:

```text
Issue Report
→ Payout Frozen
→ Dispute
→ Admin Resolution
```

---

## 11.4. Grace Period

Sau Session, hệ thống mở **12h grace** (`GracePeriodStartedAt` → `GracePeriodEndsAt`).

* Student có thể report issue trong cửa sổ này.
* Không có report → `AutoPayoutJob` tự chuyển `AwaitingPayout → Completed`, set `IsPayoutReleased = true`, debit Tutor Pending và credit Tutor Available.
* Có report → payout bị freeze cho đến khi Admin resolve dispute.
* Hết grace và đã release thì không thể dispute.

Earning chưa được release cho Session đang chờ grace hoặc đang có dispute.

---

## 11.5. Learning Record

Tutor ghi nhận thông tin học tập sau Session.

Student có thể xem Learning Record để theo dõi quá trình học.

---

# 12. Financial & Payment Flow

## 12.1. Payment

Student thanh toán cho Enrollment.

```text
Student
→ Payment
→ Platform Holding
→ Enrollment Active
```

---

## 12.2. Platform Holding

Platform giữ tiền trong thời gian Service được delivery.

Mục đích:

* Protect Student.
* Protect Tutor.
* Enable Refund.
* Enable Dispute resolution.
* Control Session-based earnings.

---

## 12.3. Session Earning

Ví dụ:

```text
Enrollment:
3,000,000đ
20 Sessions

Base Session Value:
150,000đ
```

Sau khi Session đủ điều kiện release:

```text
Session Completed
→ Calculate earning
→ Apply platform fee
→ Tutor Balance
```

---

## 12.4. Rounding

Ví dụ:

```text
1,000,000đ / 3

Session 1 = 333,333đ
Session 2 = 333,333đ
Session 3 = 333,334đ
```

Tổng luôn bằng:

```text
1,000,000đ
```

---

## 12.5. Tutor Balance

Tutor có:

* Pending earnings.
* Available balance.
* Held balance (tiền giữ do dispute đang mở).
* Withdrawal history.

Chỉ số dư khả dụng (`Withdrawable = AvailableBalance`) mới có thể withdraw (DEC-WD-001).

---

## 12.6. Withdrawal

Flow:

```text
Pending
→ Processing
→ Completed
```

hoặc:

```text
Pending / Processing
→ Failed
```

Khi tạo yêu cầu, trạng thái khởi tạo là `Pending` (không phải `Requested`). Nếu failed, amount được hoàn về Available balance theo financial policy.

---

## 12.7. Unified Wallet System (Hệ Thống Ví Người Dùng Hợp Nhất)

Mỗi User sở hữu một Ví (`Wallet`) duy nhất (User 1:1 Wallet) quản lý toàn bộ nguồn vốn học tập và thù lao giảng dạy:

* **Available Balance:** Số dư khả dụng dùng để thanh toán khóa học hoặc tạo yêu cầu rút tiền về tài khoản ngân hàng.
* **Pending Balance:** Tiền ký quỹ Escrow đang giữ chờ giải ngân từng buổi học qua 12h Grace Period (dành cho gia sư).
* **Withdrawing Balance:** Số tiền đang được phong tỏa trong quá trình rút tiền (`Withdrawal` ở trạng thái `Pending` hoặc `Processing`).
* **Bất biến số dư:** `AvailableBalance >= 0`, `WithdrawingBalance >= 0`, và `PendingBalance >= 0` được bảo vệ bằng Database Check Constraint `CK_Wallet_NonNegativeBalances`.

### Nạp tiền vào Ví (Top-up Flow)
1. Student khởi tạo yêu cầu nạp tiền với số tiền cụ thể.
2. Hệ thống sinh mã tham chiếu giao dịch duy nhất `TOPUP...` và tạo liên kết chuyển hướng sang Cổng thanh toán VNPay Sandbox.
3. Student thanh toán an toàn qua cổng VNPay (thẻ ATM nội địa test hoặc ứng dụng ngân hàng).
4. Cổng VNPay gửi webhook / Callback đối soát kèm chữ ký bảo mật SHA-512.
5. Tiền được tự động ghi có trực tiếp vào ví người dùng kèm theo bản ghi sổ cái bất biến `WalletTransaction` loại `TopUpCredit`.

### Thanh toán Khóa học (Wallet hoặc VNPay)
* Student có thể chọn thanh toán bằng **số dư Ví** hoặc **VNPay trực tiếp** tại checkout.
* Ví là phương thức chính, nhưng **không bắt buộc 100% ví**. Nếu chọn ví và số dư không đủ, Student được điều hướng nạp thêm tiền.
* Thanh toán bằng ví được thực hiện trong một Database Transaction duy nhất:
  - Khóa dòng bi quan (`SELECT ... FOR UPDATE`) trên `Wallet`.
  - Kiểm tra `AvailableBalance >= TotalAmount`.
  - Trừ tiền `AvailableBalance` và tạo `WalletTransaction` loại `CoursePaymentDebit`.
  - Ghi nhận `Transaction` của hệ thống ở trạng thái `Held` để đưa tiền vào Platform Holding (Escrow).
  - Chuyển `Booking` sang `Paid` và kích hoạt `Enrollment` sang `Active`.
* Thanh toán VNPay trực tiếp đi qua cổng thanh toán; IPN thành công cũng đưa Booking sang `Paid` và kích hoạt Enrollment.

### Rút tiền Học viên (Student Withdrawal Flow)
* **Số dư tối thiểu:** 50.000 VNĐ.
* **Quy trình:**
  ```text
  Pending (Tạm giữ Available → Reserved)
  → Processing (Admin nhận xử lý chuyển khoản)
  → Completed (Admin xác nhận chuyển khoản thành công, khấu trừ Reserved)
  ```
  hoặc:
  ```text
  Pending / Processing → Failed (Hủy rút tiền, hoàn trả Reserved → Available kèm lý do)
  ```

---

## 12.8. Student Refund & Re-booking Flow

Toàn bộ các luồng hoàn tiền trên nền tảng (do Student hủy khóa học, Tutor hủy khóa học, hủy buổi học đơn lẻ, hoặc giải quyết tranh chấp Dispute) đều được định tuyến **trực tiếp và tức thì vào Ví Học Viên**:

```text
Cancellation / Dispute Resolution
→ Platform Escrow / Holding Release
→ Credit trực tiếp vào StudentWallet.AvailableBalance
→ Ghi vết StudentWalletTransaction (Type: RefundCredit, Append-only)
```

* **Lợi ích:** Học viên nhận lại tiền ngay lập tức mà không cần chờ đợi cổng thanh toán hoàn tiền ngoại vi kéo dài 7-14 ngày.
* **Tái sử dụng:** Học viên có thể dùng số dư hoàn tiền để đăng ký ngay khóa học khác hoặc tạo yêu cầu rút tiền về ngân hàng bất kỳ lúc nào.

---

# 13. Review, Rating, Dispute & Trust

## 13.1. Review Eligibility

Student có thể review sau khi Enrollment kết thúc theo điều kiện review policy.

Review đại diện cho experience với Service/Tutor.

---

## 13.2. Review

Student có thể:

* Rating.
* Written review.

Một Enrollment không tạo vô hạn reviews.

---

## 13.3. Tutor Response

Tutor có thể reply Review.

---

## 13.4. Review Moderation

Review được publish theo normal flow.

Admin chỉ can thiệp khi:

* Review bị report.
* Vi phạm policy.
* Vi phạm trust/safety rules.

Admin có thể remove review với reason.

---

## 13.5. Dispute

Dispute là formal resolution mechanism, chỉ mở được **pre-release** trong 12h grace của Session.

Không sử dụng Review hoặc Chat như substitute cho Dispute.

---

## 13.6. Trust & Safety

User có thể:

* Report.
* Block.

Admin có thể:

* Investigate.
* Warn.
* Suspend.
* Ban.
* Remove violating content/service.

---

# 14. Messaging & Communication

## 14.1. Student ↔ Tutor Messaging

Student và Tutor có thể chat để:

* Hỏi về Service.
* Làm rõ yêu cầu.
* Coordinate learning.

---

## 14.2. Conversation Boundary

Chat không tự động:

* Create Enrollment.
* Create Payment.
* Create Session.

Chat chỉ là communication layer.

---

## 14.3. Custom Agreement — REMOVED (v1.3)

> Đã xóa hẳn. Chat chỉ là communication layer, không sinh agreement.

---

## 14.4. File Sharing

Conversation có thể hỗ trợ sharing relevant files/links.

---

## 14.5. Bypass Prevention

Student/Tutor không được cố ý sử dụng messaging để bypass platform transaction.

---

## 14.6. Admin Access

Admin chỉ access conversation context khi cần cho:

* Dispute.
* Report.
* Trust & Safety.
* Investigation.

---

## 14.7. MVP Communication Scope

MVP không bao gồm:

* Voice call.
* Video call.
* Group chat.
* Advanced communication system.

---

# 15. Notifications & System Events

## 15.1. Principle

System Event và Notification là hai concept khác nhau.

```text
Business Event
→ Business Consequences
→ Notification
```

Notification không quyết định business state.

---

## 15.2. Core System Events

Các event chính gồm:

### Marketplace

* TutorApplicationSubmitted.
* TutorApplicationApproved.
* TutorApplicationRejected.

### Enrollment

* PaymentSucceeded.
* EnrollmentActivated.
* EnrollmentCancelled.

### Session

* SessionScheduled.
* SessionRescheduled.
* SessionCancelled.
* GracePeriodStarted.
* SessionIssueReported.
* SessionCompleted.

### Finance

* EarningCreated.
* RefundCreated.
* RefundCompleted.
* RefundFailed (v1.1).
* WithdrawalRequested.
* WithdrawalCompleted.
* WithdrawalFailed.

### Trust

* ReviewCreated.
* DisputeCreated.
* DisputeResolved.
* ReportCreated.
* `PlatformSettingChanged` was proposed in v1.1; the current implementation has no admin fee-setting mutation event.

---

## 15.3. Notification Channels

MVP:

* In-app notification (SignalR `/hubs/notifications` push và Notification Center).
* Email được gửi trực tiếp sau khi giao dịch thành công. Nếu gửi thất bại, hệ thống ghi log và giữ thông báo trong ứng dụng.
  * Hỗ trợ các sự kiện domain cốt lõi (Session, Grace Period, Escrow, Refund, Withdrawal, Dispute) và các sự kiện bảo mật danh tính (`AccountVerification`, `PasswordChanged`).
  * Môi trường cá nhân / Development: `LogOnlyEmailSender` ghi log chi tiết vào console.
  * Môi trường Production: `MailKitEmailSender` tích hợp MailKit SMTP (Gmail, custom SMTP).

Không yêu cầu SMS.

---

## 15.4. Notification Center

User có thể:

* View notifications.
* Mark as read.
* Mark all as read.

---

## 15.5. Deep Linking

Notification phải dẫn user đến context liên quan.

Ví dụ:

```text
Payment Successful
→ Payment / Enrollment

Session Issue Reported
→ Session / Dispute

You earned 150,000đ
→ Wallet Transaction

Dispute Resolved
→ Dispute
```

---

## 15.6. Critical Notifications

Các notification quan trọng (`IsCritical = true`) không thể bị tắt hoàn toàn:

* Payment & Enrollment (`PaymentSucceeded`, `EnrollmentActivated`, `EnrollmentCancelled`).
* Session (`SessionCancelled`, `SessionIssueReported`).
* Refund (`RefundCreated`, `RefundCompleted`, `RefundFailed`).
* Withdrawal (`WithdrawalRequested`, `WithdrawalCompleted`, `WithdrawalFailed`).
* Dispute (`DisputeCreated`, `DisputeResolved`).
* Security & Identity (`AccountVerification`, `PasswordChanged`).

---

## 15.7. Session Reminder

System gửi reminder trước Session.

MVP đề xuất:

> 24 hours before Session.

---

## 15.8. Grace Period Reminder

Sau khi Session kết thúc, hệ thống thông báo **GracePeriodStarted** cho Student.

Nếu Student không report issue trong 12h:

```text
Grace Period Ends
→ Auto-complete
→ Payout Released
```

Không còn Attendance Reminder.

---

# 16. Admin Operations & Platform Governance

## 16.1. User Management

Admin có thể:

* View User.
* Suspend User.
* Reactivate User.
* Ban User.

Account statuses:

```text
Active
Suspended
Banned
```

---

## 16.2. Tutor Approval

Admin review Tutor application.

```text
Pending
├── Approved
└── Rejected
```

Rejection phải có reason.

Tutor có thể resubmit nếu policy cho phép.

---

## 16.3. Service Moderation

Admin không manually approve mọi Service.

Admin có thể:

* Unpublish Service.
* Remove violating content.
* Require Tutor correction.

Admin không silently edit Service content thay cho Tutor.

---

## 16.4. Enrollment Oversight

Admin có read visibility vào Enrollment.

Admin chỉ can thiệp trong exceptional situations.

---

## 16.5. Administrative Cancellation

Admin có thể cancel Enrollment trong exceptional cases:

* Fraud.
* Serious safety issue.
* Tutor banned.
* Platform error.
* Dispute resolution.

Reason bắt buộc.

Financial consequences phải được xử lý rõ ràng.

---

## 16.6. Refund Management

Admin có thể xử lý refund khi policy cho phép.

Mọi refund phải có:

* Amount.
* Reason.
* Related transaction.
* Audit record.

---

## 16.7. Withdrawal Management

Admin quản trị và điều phối các yêu cầu rút tiền của Gia sư qua giao diện `/admin/withdrawals`:
* Xem danh sách lệnh rút tiền phân trang, lọc theo trạng thái (`Pending`, `Processing`, `Completed`, `Failed`).
* Xem chi tiết thông tin tài khoản ngân hàng thụ hưởng và hồ sơ gia sư.
* Chuyển trạng thái sang `Processing` khi tiếp nhận chi trả.
* Xác nhận hoàn tất `Completed` khi ngân hàng đã chuyển tiền thành công, phát sinh sự kiện `WithdrawalCompletedEvent` và ghi Audit Log.
* Đánh dấu `Failed` kèm lý do lỗi bắt buộc: Hệ thống hoàn trả số tiền tạm giữ về lại `AvailableBalance` của gia sư (`wallet.RefundFailedWithdrawal`), phát sinh sự kiện `WithdrawalFailedEvent`, gửi email thông báo và ghi Audit Log.

Admin không được tùy ý sửa Tutor Balance ngoài các flow đã định nghĩa.

Financial adjustment phải được tạo thành explicit record.

---

## 16.8. Dispute Resolution

Admin review:

* Student statement.
* Tutor statement.
* Session information and 12h grace/issue-report data.
* Conversation context.
* Evidence.
* Financial records.

Resolution có thể:

* Student wins.
* Tutor wins.
* Partial adjustment.
* No action.

---

## 16.9. Report & Trust/Safety

Admin xử lý Reports và có thể:

* Dismiss.
* Warn.
* Suspend.
* Ban.
* Remove violating content.

---

## 16.10. Review Moderation

Admin có thể remove reported review nếu vi phạm policy.

Reason bắt buộc.

---

## 16.11. Platform Configuration

Admin configuration hiện hành:

* **Platform fee** — active, versioned qua endpoint riêng.
* **Review window** — active, default 30 ngày (`ReviewWindowDays`).
* **Cancellation policy / Refund rules / Withdrawal rules** — key tồn tại nhưng value là JSON opaque;
  rule hiện được hardcode trong handler, các setting này **chưa được nối** vào hành vi.
* **Grace period duration** — **không configurable** trong code hiện tại: `AutoPayoutJob` hardcode 12 giờ.
  Key legacy `VerificationWindowHours` (default 24) vẫn còn trong danh sách nhưng không được job đọc.

Policy changes áp dụng cho transactions mới theo rule tương ứng.

Historical transactions không bị thay đổi retroactively.

### v1.1 fee versioning decision (historical; superseded)

Phí sàn versioned qua `PlatformSetting` + `PlatformSettingVersion`; mỗi Enrollment snapshot `PlatformFeeRate` + `FeePolicyVersion` tại lúc tạo. Tại thời điểm v1.1, các policy còn lại (cancellation/refund/withdrawal/review) vẫn mở.

**Hiện trạng 2026-10-27:** Migration `RemovePlatformSettingsAndVersions` đã bỏ hai bảng cấu hình/version và `FeePolicyVersion`. `EnrollmentActivationService` đọc `PlatformFeeRate` từ cấu hình, snapshot lên Enrollment lúc kích hoạt; không có API admin thay đổi phí sàn. Phí được tính theo từng khoản giải ngân, dùng snapshot này. Những câu ở trên ghi lại quyết định v1.1, không mô tả API/schema hiện tại.

---

## 16.12. Audit Log

Các Admin actions quan trọng phải được audit.

Audit phải xác định được:

```text
Who?
What?
Why?
When?
What was affected?
```

---

# 17. Business Lifecycle Overview

## 17.1. Standard Service Flow

```text
Tutor Approved
    ↓
Create Service
    ↓
Publish Service
    ↓
Student Discovers
    ↓
View Trial Lesson
    ↓
Accept Service
    ↓
Payment
    ↓
Enrollment Active
    ↓
Schedule
    ↓
Sessions
    ↓
12h Grace Period
    ↓
Session Completed
    ↓
Earning Released
    ↓
Tutor Balance
    ↓
All Service Obligations Completed
    ↓
Enrollment Completed
    ↓
Review
```

---

# 18. Custom Service Flow — REMOVED (v1.3)

> Xóa hẳn. Chỉ còn Standard Service Flow (§17).

---

# 19. Cancellation Flow

```text
Cancellation Request
        ↓
Apply Cancellation Policy
        ↓
Determine Financial Consequence
        ↓
Cancel Enrollment / Session
        ↓
Refund where applicable
        ↓
Notify affected parties
        ↓
Audit
```

---

# 20. Tutor Cannot Continue Flow

```text
Tutor Cannot Continue
        ↓
Enrollment Cancelled
        ↓
Calculate Unused Portion
        ↓
Refund Student
        ↓
Stop Future Sessions
        ↓
Notify Student + Tutor
        ↓
Audit
```

Không có automatic Tutor transfer.

Student có thể quay lại marketplace để tìm Tutor mới.

---

# 21. Grace Period & Issue Report Flow

```text
Session Ends
      ↓
Grace Period 12h
      ↓
Student reports issue?
   ┌──┴──┐
  No    Yes
   │      │
   ▼      ▼
Auto-   Payout Frozen
complete     ↓
   │      Dispute
   ▼      ↓
Payout  Admin Resolution
Released
```

---

# 22. Grace Period Timeout Flow

```text
Session Ends
      ↓
12h Grace Period
      ↓
Issue reported?
   ┌────┴────┐
  No        Yes
   │          │
   ▼          ▼
Auto-     Dispute
complete  (pre-release)
   ↓
Payout Released
```

---

# 23. Dispute Flow

```text
Issue
 ↓
Dispute Created
 ↓
Financial Hold if applicable
 ↓
Admin Investigation
 ↓
Resolution
 ├── Student Wins
 ├── Tutor Wins
 ├── Partial Adjustment
 └── No Action
 ↓
Financial Resolution
 ↓
Notify Parties
 ↓
Audit
```

---

# 24. Financial Lifecycle

```text
Student Payment
       ↓
Platform Holding
       ↓
Enrollment Active
       ↓
Session Delivery
       ↓
12h Grace Period
       ↓
Session Completed
       ↓
Session Earning
       ↓
Platform Fee
       ↓
Tutor Balance
       ↓
Withdrawal
```

Refund path:

```text
Platform Holding
       ↓
Refund
       ↓
Student
```

Dispute path (pre-release only):

```text
Session AwaitingPayout
       ↓
Payout Frozen in escrow
       ↓
Admin Resolution
       ↓
Release / Refund / Adjustment
```

---

# 25. Non-Functional Product Principles

Các nguyên tắc này ở cấp product, không phải implementation requirements.

## 25.1. Transparency

Student và Tutor phải hiểu:

* Họ đang mua gì.
* Họ đang trả bao nhiêu.
* Session nào đã hoàn thành.
* Tutor đã earning bao nhiêu.
* Refund bao nhiêu.
* Vì sao một dispute được resolution theo một kết quả.

---

## 25.2. Financial Traceability

Mọi money movement phải có thể giải thích được:

```text
Payment
→ Holding
→ Session Allocation
→ Earning
→ Fee
→ Balance
→ Withdrawal
```

---

## 25.3. Immutable History

Lịch sử quan trọng không bị silently rewritten.

Correction được thể hiện bằng adjustment/new record.

---

## 25.4. User Control

Student tự quyết định:

* Tutor nào.
* Service nào.
* Có accept hay không.
* Có tiếp tục hay cancel theo policy.

Tutor tự quyết định:

* Service cung cấp.
* Schedule đề xuất.
* Việc nhận Student.

Admin chỉ can thiệp khi cần governance.

---

# 26. MVP Scope

## Included

### Student

* Account.
* Marketplace discovery.
* Tutor profile.
* Service discovery.
* Trial Lesson.
* Messaging.
* Payment.
* Enrollment.
* Schedule.
* Session.
* 12h grace period & issue reporting.
* Learning Record viewing.
* Cancellation.
* Refund.
* Dispute.
* Review.
* Notification.

### Tutor

* Tutor application.
* Tutor approval.
* Profile.
* Service.
* Trial Lesson.
* Messaging.
* Enrollment management.
* Schedule.
* Session management.
* Issue/dispute response.
* Learning Record.
* Earnings.
* Balance.
* Withdrawal.
* Review response.

### Admin

* Tutor approval.
* User management.
* Service moderation.
* Enrollment oversight.
* Refund.
* Withdrawal operations.
* Dispute.
* Report.
* Review moderation.
* Platform configuration.
* Audit.

---

# 27. Explicitly Out of Scope for MVP

* Automatic Tutor matching.
* Automatic Tutor replacement.
* Voice calling.
* Video calling.
* Group tutoring.
* Complex subscription billing.
* Native mobile applications.
* SMS notification.
* Advanced AI Tutor matching.
* Automated fraud scoring.
* Automated dispute resolution.
* Multi-level Admin RBAC.
* Advanced marketing automation.
* Complex notification automation.
* Full CMS.
* Advanced Tutor ranking algorithm.

---

# 28. Success Criteria

TutorHub MVP được xem là đạt product goals khi:

### Student

Có thể hoàn thành:

```text
Discover
→ Evaluate
→ Communicate
→ Purchase
→ Learn
→ Accept (or report issue in 12h grace)
→ Review
```

một cách rõ ràng.

### Tutor

Có thể hoàn thành:

```text
Apply
→ Get Approved
→ Publish
→ Acquire Student
→ Deliver Service
→ Earn
→ Withdraw
```

### Platform

Có thể:

```text
Protect Payment
→ Track Sessions
→ Resolve Conflicts
→ Handle Refund
→ Handle Dispute
→ Govern Marketplace
```

mà không cần Admin can thiệp vào các flow bình thường.

---

# 29. Final Product Principle

TutorHub không đơn giản là:

> "Website tìm gia sư."

và cũng không đơn giản là:

> "Website bán khóa học."

TutorHub là:

> **A service-based tutoring marketplace where students discover tutors, purchase learning services, learn through structured sessions, get a 12-hour window to report issues after each session, and pay tutors progressively as sessions are successfully delivered.**

Core product loop:

```text
DISCOVER
   ↓
EVALUATE
   ↓
COMMUNICATE
   ↓
PAY
   ↓
LEARN
   ↓
GRACE / ACCEPT
   ↓
EARN
   ↓
REVIEW
```

Với lớp bảo vệ xuyên suốt:

```text
       TRUST
        │
        ├── Payment Protection
        ├── 12h Grace Period
        ├── Refund
        ├── Dispute
        ├── Review
        ├── Report
        └── Admin Governance
```

**PRD Status: FINAL — Business Baseline, synced with implementation (v1.5, 2026-10-20).**
