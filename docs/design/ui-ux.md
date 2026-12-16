# TutorHub — Design System Specification (`DESIGN.md` v3)

**Product:** TutorHub — Nền tảng kết nối Gia sư & Học viên trực tuyến
**Core model:** Service / Package-based Learning với bảo chứng Escrow giải ngân tự động 12h (Auto-Payout Grace Period)
**Status:** Canonical visual specification — Design System v3
**Stack:** React 18 + Vite 7 + Tailwind CSS 3.4 + Lucide Icons + Be Vietnam Pro (JavaScript thuần, không TypeScript)

> V3 giữ nhận diện cobalt đáng tin cậy của TutorHub nhưng chuyển từ giao diện
> SaaS đồng dạng sang ý niệm **Learning Journey, Protected by Trust**: hành trình
> học tập rõ tiến độ, giao dịch được bảo chứng, và mỗi vai trò luôn thấy được
> bước tiếp theo. Đây là tiêu chuẩn duy nhất còn hiệu lực.

---

## 1. Brand Identity & Experience Direction

TutorHub là **hành trình học tập được bảo chứng bởi niềm tin**. Sản phẩm kết nối
con người trước, đồng thời làm cho mọi cam kết học tập và dòng tiền trở nên dễ hiểu.
Giao diện phải truyền đạt 4 giá trị:

| Giá trị | Biểu đạt thị giác |
|---|---|
| **Clarity** (Rõ ràng) | Nền sáng, khoảng trắng rộng, phân cấp chữ dứt khoát |
| **Trust** (Tin cậy) | Primary Blue ổn định, số liệu tài chính tabular, trạng thái Escrow minh bạch |
| **Momentum** (Tiến triển) | Rail/timeline cho biết đã làm gì, đang ở đâu, bước tiếp theo |
| **Human-Centered** | Ảnh thật, avatar thật, copy tiếng Việt tự nhiên, hành động theo ngữ cảnh |

**Visual signature:** learning-progress rail, nhịp nội dung editorial, canvas porcelain
mát và ink navy. Card, pill, gradient và shadow chỉ dùng khi chúng thể hiện cấu trúc
hoặc trạng thái; không lặp cùng một kiểu card cho mọi nội dung.

---

## 2. Color Palette

> **Nguồn sự thật duy nhất:** `frontend/src/shared/styles/tokens.css`.
> `tailwind.config.js` chỉ ánh xạ tên ngữ nghĩa → `rgb(var(--token) / <alpha-value>)`.
> **Không viết hex trực tiếp trong JSX.**

### 2.1 Brand

| Token | Hex | Vai trò |
|---|---|---|
| `--brand-primary-600` | `#2563EB` | **Primary** — CTA chính, link, active nav, focus ring |
| `--brand-primary-700` | `#1D4ED8` | Primary hover / pressed |
| `--brand-primary-500` | `#3B82F6` | Primary sáng, biểu đồ, progress |
| `--brand-primary-50` | `#EFF6FF` | Nền subtle, badge nhạt |
| `--brand-primary-100` | `#DBEAFE` | Viền subtle, chip |
| `--brand-secondary-500` | `#F59E0B` | Accent có kiểm soát — điểm nhấn hiếm, không dùng cho CTA chung |
| `--brand-secondary-600` | `#D97706` | Holding/escrow; chỉ dùng theo ngữ nghĩa |
| `--brand-secondary-50` | `#FFFBEB` | Nền holding/escrow nhạt |
| `--brand-navy-900` | `#0F172A` | Sidebar tối, footer, dark chrome |
| `--brand-navy-950` | `#0B0F17` | Sidebar sâu nhất |

### 2.2 Neutral (slate scale)

| Token | Hex | Vai trò |
|---|---|---|
| `--neutral-50` | `#F8FAFC` | **Canvas** — nền ứng dụng sáng |
| `--neutral-100` | `#F1F5F9` | Nền hover, table header |
| `--neutral-200` | `#E2E8F0` | **Border** mặc định |
| `--neutral-400` | `#94A3B8` | **Text muted** — placeholder, timestamp, mã hash |
| `--neutral-500` | `#64748B` | Text phụ trợ |
| `--neutral-600` | `#475569` | **Text secondary** — nhãn, mô tả |
| `--neutral-900` | `#0F172A` | **Text primary** — tiêu đề, số tiền |

### 2.3 Semantic — tài chính & trạng thái (BẤT BIẾN NGHIỆP VỤ)

| Token | Hex | Ý nghĩa backend | Ứng dụng UI |
|---|---|---|---|
| `--semantic-success` | `#10B981` | `AvailableBalance`, `SessionPayoutCredit`, `Paid`, `Completed` | Số dư khả dụng, badge "Đã hoàn thành" |
| `--semantic-success-subtle` | `#ECFDF5` | — | Nền thẻ thu nhập |
| `--semantic-holding` | `#D97706` | `HoldingExpiresAt` (15m), `PendingBalance`, `Proposed`, `AwaitingPayout` | Countdown giữ chỗ, đếm ngược giải ngân 12h, tiền trong Escrow |
| `--semantic-holding-subtle` | `#FFFBEB` | — | Nền banner đếm ngược |
| `--semantic-danger` | `#EF4444` | `DisputeActive`, `Banned` | Báo cáo sự cố, tài khoản bị khóa |
| `--semantic-danger-subtle` | `#FEF2F2` | — | Nền thẻ tranh chấp |
| `--semantic-info` | `#3B82F6` | `EnrollmentActive`, `Scheduled`, `UnderReview` | Tiến độ học, lịch sắp tới |

> ⚠️ **`holding` (#D97706) cố ý khác `secondary` (#F59E0B).** Secondary chỉ là
> accent hiếm; holding là ngữ nghĩa tiền đang bị giữ. Trộn hai màu này làm
> người dùng đọc sai trạng thái tài chính.

### 2.4 Quy ước tiền tệ
- VND, phân cách dấu chấm: `2.500.000 ₫`.
- **Số tiền dùng component `<Money>`** (`components/ui/Money.jsx`): Be Vietnam Pro semibold +
  `tabular-nums` (số thẳng cột mà vẫn hiện đại) + đơn vị ₫ thu nhỏ 0.8em.
- `formatCurrency` chỉ dùng cho chuỗi trong toast/logic, không dùng để render số tiền lớn.
- **`font-mono` (JetBrains Mono) chỉ dùng cho**: mã GD, `correlationId`, countdown,
  traceId, timestamp kỹ thuật — **không dùng cho tiền tệ, đếm số, phần trăm**.
- Ngày giờ: lưu UTC, hiển thị `Asia/Ho_Chi_Minh` qua `formatDateTime`.

### 2.5 Kiến trúc token ba lớp

1. **Primitive:** màu, spacing, type, radius, shadow, motion (`--color-cobalt-*`, `--space-*`).
2. **Semantic:** ý định sản phẩm (`--color-primary`, `--color-background`, `--semantic-holding`).
3. **Component:** quyết định cho primitive UI (`--button-height-md`, `--card-radius`).

Component và page chỉ dùng semantic/component token. Alias v2 được giữ trong giai
đoạn chuyển đổi, nhưng không được tạo usage mới.

---

## 3. Typography

**Font chính: Be Vietnam Pro.** JetBrains Mono chỉ cho mã định danh, countdown và timestamp kỹ thuật.

> **Ghi chú (2026-09-26):** mục này trước đây ghi *Inter*. Thực tế `tokens.css` +
> `tailwind.config.js` đã chạy **Be Vietnam Pro** (Inter vẫn được nạp sẵn trong
> bundle cho các mục chưa chuyển). Vì code và bundle là nguồn sự thật, chuẩn hoá
> docs theo code: **Be Vietnam Pro là font chính.** Inter giữ lại làm fallback.
> Chi tiết font động: `frontend/src/shared/styles/tokens.css`, `tailwind.config.js`.

| Cấp bậc | Size / Line-height | Weight | Ứng dụng |
|---|---|---|---|
| Display Hero | `36px / 1.2` | 700 | Tiêu đề hero, số dư ví tổng |
| Heading 1 | `28px / 1.3` | 700 | Tiêu đề trang |
| Heading 2 | `22px / 1.35` | 600 | Tiêu đề khối |
| Heading 3 | `18px / 1.4` | 600 | Tiêu đề thẻ, tên gia sư |
| Body Large | `16px / 1.5` | 400–500 | Mô tả gói học |
| Body Regular | `14px / 1.5` | 400 | Nội dung, bảng, form |
| Caption | `12px / 1.4` | 500 | Tag, trạng thái, thời gian tương đối |
| Label | `12–14px / 1.4` | 500–600, sentence case | Nhãn trường, nhãn cột |
| Monospace Technical | `14px / 1.4` | 600 | Countdown, `PaymentGatewayRef`, `CorrelationId` |

---

## 4. Spacing, Radius & Elevation

### 4.1 Spacing (cơ số 4px)
`4 · 8 · 12 · 16 · 24 · 32 · 40 · 64 · 80`
Dùng thang mặc định Tailwind (`gap-1`…`gap-20`). Mật độ **thoáng**: section cách
nhau `space-y-6`…`space-y-8`, card padding `p-5`…`p-6`.

### 4.2 Radius
| Token | Giá trị | Dùng cho |
|---|---|---|
| `rounded-brand-sm` | `6px` | Badge, tag |
| `rounded-brand-md` | `10px` | Button, input, select |
| `rounded-brand-lg` | `16px` | Card, modal, chat bubble |
| `rounded-brand-xl` | `24px` | Container lớn, panel |
| `rounded-pill` | `9999px` | Pill badge, avatar |

### 4.3 Elevation
`shadow-brand-sm` (viền nổi nhẹ) · `shadow-brand-md` (card) ·
`shadow-brand-lg` (dropdown, popover) · `shadow-brand-xl` (modal, drawer).

**Nguyên tắc:** nền sáng + viền `border` mảnh là mặc định; bóng đổ chỉ dùng khi
phần tử thực sự nổi lên khỏi mặt phẳng (popover, modal, dropdown).

### 4.4 Glass (chỉ dùng cho overlay/navbar dính)
```css
.glass-surface      /* navbar dính, panel nổi trên nội dung */
.glass-panel-premium
.glass-panel-dark   /* overlay trên sidebar tối */
```

---

## 5. Iconography

- **Bộ icon: Lucide** (`lucide-react`) — outline, stroke `2px`, đầu nét bo tròn.
- **Grid chuẩn 24px.** Scale cho phép: `16px` (inline/phụ), `20px` (nút, nav),
  `24px` (mặc định), `32px` (empty state, hero nhỏ).
- Icon-only button **bắt buộc** có `aria-label`.
- Filled/solid chỉ dùng cho hành động quan trọng (trạng thái đã chọn, CTA chính);
  mặc định là outline.
- Wrapper chuẩn: `src/components/ui/Icon.jsx` + `src/lib/iconMap.js`.

---

## 6. Layout Architecture

### 6.1 Breakpoints
| Vùng | Hành vi |
|---|---|
| `< 640px` (mobile) | 1 cột, sidebar → drawer, bottom dock, sticky action bar |
| `640–1023px` (tablet) | 2 cột, sidebar → rail icon hoặc drawer |
| `≥ 1024px` (desktop) | Sidebar cố định `240px` + main `calc(100% - 240px)` |
| Container tối đa | `1280px` (`max-w-7xl`) cho trang public |

### 6.2 Shell
```text
PublicTopbar      Guest & public: logo · search · nav · CTA · login
WorkspaceShell    Student/Tutor/Admin: sidebar tối 240px + topbar + canvas sáng
                  < 1024px: sidebar → rail/drawer
AuthShell         Thẻ căn giữa, nền sáng tối giản
```
- **Sidebar tối** (`--brand-navy-900`), item active dùng `--brand-primary-600`.
- Header dính dùng bề mặt có độ trong vừa đủ; glass không phải phong cách mặc định.
- Mobile dùng tối đa 5 mục bottom navigation và sticky action theo ngữ cảnh.

### 6.3 Dashboard mẫu
```text
┌────────────┬──────────────────────────────────────────────┐
│ SIDEBAR    │ Topbar: breadcrumb · search · 🔔 · avatar     │
│ (navy 240) ├──────────────────────────────────────────────┤
│            │ Vùng nội dung trên canvas sáng #F8FAFC        │
│  • item    │ ┌────────┐ ┌────────┐ ┌────────┐ ┌────────┐  │
│  • item    │ │ StatCard│ │ StatCard│ │ StatCard│ │ StatCard│ │
│  • ACTIVE  │ └────────┘ └────────┘ └────────┘ └────────┘  │
└────────────┴──────────────────────────────────────────────┘
```

---

## 7. Signature Components

### 7.0 Learning Progress Rail
- Kết nối các bước khám phá → đăng ký → xếp lịch → học → giải ngân/hoàn tất.
- Mỗi điểm có nhãn trạng thái, thời gian và một hành động tiếp theo rõ ràng.
- Không chỉ dùng màu: trạng thái phải có icon/label và nội dung hỗ trợ.
- Trên mobile chuyển thành danh sách dọc, không tạo cuộn ngang bắt buộc.

### 7.1 Holding Countdown (15 phút Checkout & 12 giờ Grace Period)
- **15 phút Booking Hold:** Deadline lấy từ `holdingExpiresAt` của server, **không** đếm cục bộ từ đầu.
  - 3 trạng thái: Calm (`> 5 phút`, holding-subtle) → Caution (`2–5 phút`, đậm hơn)
    → Emergency (`< 2 phút`, danger-subtle, nhịp `pulse`).
  - Chạm `00:00`: khoá CTA thanh toán, hiện nút "Tạo lại đơn hàng".
- **12 giờ Auto-Payout Grace Period:** Đếm ngược từ `gracePeriodEndsAt` sau khi buổi học kết thúc (`AwaitingPayout`). Sau 12 giờ không có tranh chấp/báo cáo sự cố, hệ thống tự động giải ngân.

### 7.2 Grace Period Countdown Card (`GracePeriodCard`)
- Hiển thị đồng hồ đếm ngược 12 giờ (`timeLeft`) dựa trên `gracePeriodEndsAt` từ server.
- Trạng thái `AwaitingPayout`: hiển thị banner holding với countdown, thông tin thời điểm tự động giải ngân, và CTA báo cáo sự cố (`ReportSessionIssue`).
- Khi có báo cáo sự cố (`hasIssueReport`): khối danger thông báo buổi học đang có sự cố cần giải quyết khiếu nại, tiền được bảo lưu an toàn.
- Khi hoàn thành và đã giải ngân (`Completed` + `isPayoutReleased`): callout success xác nhận đã hoàn tất giải ngân cho gia sư.

### 7.3 Escrow Wallet — Các chỉ số dòng tiền
`PendingBalance` · `AvailableBalance` · `WithdrawableBalance`
- `WithdrawableBalance` nổi bật nhất (success, `text-headline-1`, dùng `<Money>`), tương đương `AvailableBalance`.
- Nút rút **disabled** khi `WithdrawableBalance < 50.000 ₫`.

### 7.4 Service Package Card
Tiêu đề · mô tả · meta (số buổi / phút / trial) · giá trọn gói + giá mỗi buổi ·
CTA "Đăng ký học ngay" tạo Booking giữ chỗ 15 phút; không có luồng Custom Agreement/thương lượng riêng.

### 7.5 Session Breakdown Timeline
Progress `x / N buổi`; mỗi dòng: số buổi · giá · trạng thái · thời gian · hành động
(Xem nhật ký / Vào lớp / Dời lịch / Xếp lịch / Theo dõi khiếu nại).

### 7.6 Admin Dispute Fee Calculator
- Tranh chấp chỉ được phân xử trước khi giải ngân, từ khoản escrow của buổi học.
- Nhập `StudentRefund` trong khoảng `0..SessionPrice`; phần còn lại là `TutorGrossRelease`.
- **Khoá cứng:** `StudentRefund + TutorGrossRelease = SessionPrice` cho phán quyết có biến động tài chính.
- Hiển thị riêng `TutorNetPayout` và phí sàn, được tính từ `TutorGrossRelease` theo `Enrollment.PlatformFeeRate`.
- Quyết định bác đơn không làm thay đổi tài chính; escrow tiếp tục theo luồng auto-payout.

---

## 8. Motion & Loading

1. **Holding pulse** — countdown `pulse` nhẹ lan tỏa khi đang giữ chỗ.
2. **Conflict shake** — `animate-shake` (0.4s) khi phát hiện sự cố tranh chấp hoặc thao tác bị từ chối.
3. **Message pop** — tin nhắn SignalR trượt lên (`animate-fadeIn`).
4. **Skeleton, không spinner toàn trang** — `CardSkeleton`, `TableSkeleton`,
   `StatsSkeleton`, `ProfileSkeleton`, `ListSkeleton`, `DetailSkeleton`.
5. **`prefers-reduced-motion`** — tắt mọi animation/transition (đã cài trong `index.css`).

---

## 9. Accessibility

- `eslint-plugin-jsx-a11y` ở mức **error** — 0 error là điều kiện merge.
- Mọi input có `<label htmlFor>` hoặc `aria-label`.
- Icon-only button có `aria-label`.
- Tap target ≥ 44px.
- `:focus-visible` ring dùng `--brand-primary-600`.
- Tương phản chữ tiền ≥ 4.5:1 (dùng `success-strong` / `holding-strong` /
  `danger-strong` cho chữ trên nền nhạt).

---

## 10. Checklist cho Frontend Engineer

- [ ] Không hex trực tiếp trong JSX; dùng token Tailwind.
- [ ] Enum dùng đúng giá trị backend (Holding, Paid, Unscheduled, Scheduled, AwaitingPayout, Completed, Cancelled).
- [ ] Không phát minh dữ liệu ngoài `seedData.sql` / API thật.
- [ ] Ví hiển thị đúng ba số dư `AvailableBalance`, `PendingBalance`, `WithdrawingBalance` và tổng số dư nếu cần.
- [ ] Tiền dùng `<Money>`, không dùng `font-mono` cho tiền.
- [ ] Ngày giờ đã convert sang `Asia/Ho_Chi_Minh`.
- [ ] Countdown khoá CTA tại `00:00`.
- [ ] Thẻ Grace Period (`GracePeriodCard`) hiển thị countdown 12h và form báo cáo sự cố.
- [ ] Calculator tranh chấp tuân thủ `StudentRefund + TutorGrossRelease = SessionPrice` khi có phân chia tài chính.
- [ ] Icon Lucide, đúng scale, icon-only có `aria-label`.
- [ ] Đã kiểm tra 360 / 768 / 1024 / 1440 / 2560 px.

---

## 11. Phased Migration & Aliases

Migration thực hiện theo checkpoint có thể rollback độc lập:

1. **Foundation:** token, Tailwind mapping, global accessibility.
2. **Primitives:** Button, Input, Card, Badge, Callout, Dialog.
3. **Public marketplace:** home, search/listing, detail, auth, footer/mobile nav.
4. **Learning workspace:** student/tutor journey, sessions, messages, wallet.
5. **Admin & hardening:** dense data views, responsive/a11y/performance audit.

Mỗi checkpoint phải qua lint, build và visual smoke ở viewport liên quan trước khi
chuyển phase. Không đổi hợp đồng API hoặc business invariant chỉ vì redesign.

Trong lúc chuyển đổi, `tailwind.config.js` giữ alias cũ trỏ về token mới để app
không vỡ: `brand-indigo-*`, `indigo-*`, `financial-*`, `surface-*-light`,
`text-text-*`, `border-border-light`, `font-monospace-num`, `rounded-{sm6,md10,lg16,xl24}`,
`shadow-{glass,premium,glow-*}`, `.text-gradient-{indigo,emerald,amber}`,
`.glow-{indigo,emerald,amber,rose}`.

**Không thêm usage mới cho các alias này.** Chúng sẽ bị xoá sau khi migration xong.

---

*`DESIGN.md` v3 là tiêu chuẩn thiết kế chính thức của TutorHub.*
