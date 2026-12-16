const precise = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 2 });
const whole = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 });

export function formatVndNumber(value, maximumFractionDigits = 2) {
  const amount = Number(value);
  return (maximumFractionDigits === 0 ? whole : precise).format(Number.isFinite(amount) ? amount : 0);
}

export function formatCurrency(amount) {
  return `${formatVndNumber(amount)}\u00a0₫`;
}
