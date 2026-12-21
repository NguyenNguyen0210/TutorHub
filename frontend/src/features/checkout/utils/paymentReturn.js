import { userFacingError } from '../../../shared/utils/userFacingError.js';

const POLL_INTERVAL_MS = 3000;
const MAX_POLLS = 10;

// Check once immediately. Only a confirmed Pending response starts automatic reads.
export function watchPaymentReturn(read, onResult, { autoPoll = true } = {}) {
  const controller = new AbortController();
  let timer;
  let startedAt;
  let poll = 0;

  async function check() {
    let result;
    try {
      result = await read(controller.signal);
    } catch (error) {
      result = createUnverifiedPaymentResult(error);
    }
    if (controller.signal.aborted) return;

    if (autoPoll && result?.status === 'Pending') {
      // Anchor to the first Pending result. Skip slots spent waiting for a slow response.
      const now = Date.now();
      startedAt ??= now;
      const elapsed = Math.max(0, now - startedAt);
      poll = Math.max(poll + 1, Math.floor(elapsed / POLL_INTERVAL_MS) + 1);
      if (poll <= MAX_POLLS) {
        timer = setTimeout(() => {
          // A suspended tab can wake up long after its timer was due.
          if (Date.now() - startedAt > MAX_POLLS * POLL_INTERVAL_MS) {
            onResult(result, false);
            return;
          }
          check();
        }, poll * POLL_INTERVAL_MS - elapsed);
        onResult(result, true);
        return;
      }
    }
    onResult(result, false);
  }

  check();
  return () => {
    clearTimeout(timer);
    controller.abort();
  };
}

const PAYMENT_MESSAGES = {
  'Payment completed successfully and is being confirmed.': 'Thanh toán đã hoàn tất. Hệ thống đang xác nhận giao dịch của bạn.',
  'Payment was not completed at the payment gateway.': 'Giao dịch chưa được hoàn tất tại cổng thanh toán VNPAY.',
  'Invalid security checksum signature.': 'Không thể xác thực thông tin giao dịch. Vui lòng kiểm tra lại hoặc liên hệ hỗ trợ.',
  'Invalid payment callback parameters.': "Thông tin thanh toán chưa hợp lệ. Vui lòng kiểm tra lịch sử thanh toán hoặc liên hệ hỗ trợ.",
};

export function createUnverifiedPaymentResult(err) {
  return {
    success: false,
    status: 'Unverified',
    message: err?.message || 'Chưa thể xác minh kết quả giao dịch do lỗi kết nối. Vui lòng kiểm tra lại.',
    bookingId: null,
    merchantReference: null,
    transactionNo: null,
    amount: null,
  };
}

export function getPaymentReturnMessage(result, isTopUp) {
  const message = result?.message?.trim();
  if (PAYMENT_MESSAGES[message]) return PAYMENT_MESSAGES[message];
  if (message && /[\u00c0-\u1ef9\u0110\u0111]/u.test(message)) return userFacingError(message, 'Vui lòng kiểm tra thông tin thanh toán trong lịch sử giao dịch.');
  if (result?.success) {
    return isTopUp
      ? "Nạp tiền thành công. Số dư khả dụng trong Ví học viên đã được cập nhật."
      : 'Thanh toán đã hoàn tất. Hệ thống đang xác nhận giao dịch của bạn.';
  }
  return 'Chưa thể xác nhận giao dịch thanh toán. Vui lòng kiểm tra thông tin giao dịch hoặc liên hệ hỗ trợ.';
}
