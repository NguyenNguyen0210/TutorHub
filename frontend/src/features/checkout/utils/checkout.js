import { MIN_TOP_UP } from '../../student-wallets/utils/walletAmounts.js';

export function walletFunding(totalPrice, availableBalance) {
  // Subtract in hundredths of a đồng before rounding the VNPay amount up.
  const missing = Math.max(0, Math.round(totalPrice * 100) - Math.round(availableBalance * 100));
  const shortfall = missing / 100;
  return { shortfall, suggestedTopUp: missing ? Math.max(MIN_TOP_UP, Math.ceil(shortfall)) : 0 };
}

export function getHoldingSeconds(expiresAt, now = Date.now()) {
  const deadline = new Date(expiresAt).getTime();
  if (!expiresAt || !Number.isFinite(deadline)) return 0;
  return Math.max(0, Math.ceil((deadline - now) / 1000));
}

export function hasBookingExpired(booking, now = Date.now()) {
  return ['Cancelled', 'Expired'].includes(booking?.status)
    || getHoldingSeconds(booking?.holdingExpiresAt, now) === 0;
}
