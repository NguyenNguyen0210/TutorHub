import { formatCurrency } from '../../../shared/utils/money.js';

export const MIN_TOP_UP = 10000;
const MAX_TOP_UP = 999_999_999_999;
export const TOP_UP_ERROR = `Số tiền nạp phải là số nguyên từ ${formatCurrency(MIN_TOP_UP)} đến ${formatCurrency(MAX_TOP_UP)}.`;

export function isValidTopUp(amount) {
  return Number.isSafeInteger(amount) && amount >= MIN_TOP_UP && amount <= MAX_TOP_UP;
}

export function validateWithdrawal(input, minimum, available) {
  const text = input.trim();
  if (!/^\d+([.,]\d{1,2})?$/.test(text)) {
    return { amount: null, error: 'Nhập số tiền không có dấu phân nhóm và tối đa 2 chữ số thập phân.' };
  }
  const amount = Number(text.replace(',', '.'));
  if (amount <= 0 || amount < minimum) {
    return { amount: null, error: `Số tiền rút tối thiểu là ${formatCurrency(minimum)}.` };
  }
  if (amount > 9_999_999_999.99) {
    return { amount: null, error: 'Số tiền rút vượt quá giới hạn 9.999.999.999,99 ₫.' };
  }
  if (amount > available) {
    return { amount: null, error: 'Số tiền rút vượt quá số dư khả dụng.' };
  }
  return { amount, error: null };
}
