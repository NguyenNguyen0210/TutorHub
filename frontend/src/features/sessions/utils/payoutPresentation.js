import { sessionReportAction } from './sessionReportAction.js';

export function payoutPresentation(session, now = Date.now()) {
  if (session.isPayoutReleased) return { state: 'released', label: 'Đã giải ngân' };
  if (session.status === 'AwaitingPayout') {
    if (session.hasIssueReport) return { state: 'dispute', label: 'Đang xử lý khiếu nại' };
    if (session.payoutBlockedReason?.trim()) return { state: 'blocked', label: 'Đang đối soát giao dịch' };
    if (sessionReportAction(session, now).canCreate) return { state: 'grace', label: 'Đang trong thời gian phản hồi' };
    return { state: 'waiting', label: 'Chờ giải ngân' };
  }
  return { state: 'unpaid', label: session.isPayoutReleased === false ? 'Chưa giải ngân' : 'Chưa có thông tin' };
}
