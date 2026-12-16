import React from 'react';
import PropTypes from 'prop-types';
import Badge from '@/shared/components/ui/Badge';
import StatusIndicator from '@/shared/components/ui/StatusIndicator';
import {
  SESSION_STATUS,
  SESSION_STATUS_META,
  WITHDRAWAL_STATUS,
  WITHDRAWAL_STATUS_META,
  TUTOR_APPLICATION_STATUS_META,
} from '@/shared/config/enums';

/**
 * Map trạng thái → (nhãn, màu) theo domain.
 *
 * Trước đây mỗi page tự viết chuỗi `status === 'X' ? ... : ...` (4 file, dễ lệch
 * nhãn với màu). Ở đây gom một chỗ; resolver truyền vào từ `config/enums` nên
 * không lặp lại nhãn.
 */
const ENROLLMENT_STATUS_META = {
  Pending: { label: 'Chờ kích hoạt', color: 'holding' },
  Active: { label: "Đang học", color: 'success' },
  Completed: { label: 'Đã hoàn tất', color: 'info' },
  Cancelled: { label: 'Đã hủy', color: 'danger' },
};

const TOPUP_STATUS_META = {
  Pending: { label: 'Chờ xác nhận', color: 'holding' },
  Confirmed: { label: 'Đã cộng tiền', color: 'success' },
  Rejected: { label: 'Đã từ chối', color: 'danger' },
};

const RESOLVERS = {
  booking: (v) => ({ Holding: { label: 'Chờ thanh toán', color: 'holding' }, Paid: { label: 'Đã thanh toán', color: 'success' }, Cancelled: { label: 'Đã hủy', color: 'neutral' }, Expired: { label: 'Đã hết hạn', color: 'neutral' } }[v] || { label: 'Đang cập nhật', color: 'neutral' }),
  dispute: (v) => ({ Open: { label: 'Đã tiếp nhận', color: 'holding' }, UnderReview: { label: 'Đang xem xét', color: 'holding' }, Resolved: { label: 'Đã giải quyết', color: 'success' }, Dismissed: { label: 'Đã bác bỏ', color: 'neutral' }, RequiresAdminFinancialIntervention: { label: 'Chờ xử lý tài chính', color: 'holding' }, RequiresAdminRefundSettlement: { label: 'Chờ xử lý hoàn tiền', color: 'holding' } }[v] || { label: 'Đang xử lý', color: 'neutral' }),
  session: (v) => SESSION_STATUS_META[v] || { label: 'Chưa rõ trạng thái', color: 'neutral' },
  enrollment: (v) => ENROLLMENT_STATUS_META[v] || { label: 'Chưa rõ trạng thái', color: 'neutral' },
  withdrawal: (v) => WITHDRAWAL_STATUS_META[v] || { label: 'Chưa rõ trạng thái', color: 'neutral' },
  topup: (v) => TOPUP_STATUS_META[v] || { label: 'Chưa rõ trạng thái', color: 'neutral' },
  application: (v) => TUTOR_APPLICATION_STATUS_META[v] || { label: 'Chưa rõ trạng thái', color: 'neutral' },
};

export function getStateMeta(domain, value) {
  if (value === null || value === undefined || value === '') {
    return { label: '—', color: 'neutral' };
  }
  const resolve = RESOLVERS[domain] || RESOLVERS.session;
  return resolve(value) || { label: 'Chưa rõ trạng thái', color: 'neutral' };
}

/**
 * StateBadge — badge trạng thái duy nhất của vùng workspace.
 * Màu = trạng thái (), không phải trang trí.
 */
export default function StateBadge({ status, domain = 'session', size = 'sm', className }) {
  const { label, color } = getStateMeta(domain, status);
  const quietStates = {
    application: { Approved: null },
    session: { Scheduled: 'event_available', Completed: 'check_circle' },
    enrollment: { Active: 'menu_book', Completed: 'check_circle' },
    withdrawal: { Completed: 'check_circle' },
    topup: { Confirmed: 'check_circle' },
    booking: { Paid: 'check_circle' },
    dispute: { Resolved: 'check_circle' },
  };
  if (Object.hasOwn(quietStates[domain] || {}, status)) {
    return <StatusIndicator variant={color} icon={quietStates[domain][status]} dot={domain === 'application'} size={size} className={className}>{label}</StatusIndicator>;
  }
  return (
    <Badge variant={color} size={size} className={className}>
      {label}
    </Badge>
  );
}

StateBadge.propTypes = {
  status: PropTypes.string,
  domain: PropTypes.oneOf([
    'booking',
    'dispute',
    'session',
    'enrollment',
    'withdrawal',
    'topup',
    'application',
  ]),
  size: PropTypes.oneOf(['sm', 'md']),
  className: PropTypes.string,
};


export { ENROLLMENT_STATUS_META, TOPUP_STATUS_META, SESSION_STATUS, WITHDRAWAL_STATUS };
