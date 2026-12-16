import React from 'react';
import PropTypes from 'prop-types';
import { cn } from '@/shared/lib/cn';
import Money from '@/shared/components/ui/Money';

/**
 * SignedAmount — biến động tiền có dấu, là neo thị giác của mọi bảng giao dịch.
 *
 * Quy tắc tiền KHÔNG dùng `font-mono` (chỉ mã kỹ thuật/timestamp mới
 * dùng mono). Vì vậy ở đây chỉ `tabular-nums` + font semibold.
 */
export default function SignedAmount({ amount, direction = null, className, showZero = true }) {
  const value = Number(amount) || 0;
  if (value === 0 && !showZero) return <span className="text-fg-muted">—</span>;

  if (direction !== 'Credit' && direction !== 'Debit') {
    return (
      <span className={cn('font-semibold tabular-nums whitespace-nowrap text-fg', className)}>
        <Money value={Math.abs(value)} />
      </span>
    );
  }

  const isCredit = direction === 'Credit';
  return (
    <span
      className={cn(
        'font-semibold tabular-nums whitespace-nowrap',
        isCredit ? 'text-success-strong' : 'text-danger-strong',
        className
      )}
    >
      {isCredit ? '+' : '−'}
      <Money value={Math.abs(value)} />
    </span>
  );
}

SignedAmount.propTypes = {
  amount: PropTypes.number,
  direction: PropTypes.oneOf(['Credit', 'Debit']),
  className: PropTypes.string,
  showZero: PropTypes.bool,
};

