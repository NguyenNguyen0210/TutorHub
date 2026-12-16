export function sessionReportAction(session, now = Date.now()) {
  if (!session?.id) return { canCreate: false, href: null, label: 'Báo cáo / khiếu nại', reason: 'Thiếu thông tin buổi học.' };
  if (session.hasIssueReport) return { canCreate: false, href: '#session-protection', label: 'Xem khiếu nại', reason: '' };
  let reason = '';
  if (session.status === 'Cancelled') reason = 'Buổi học đã hủy. Liên hệ hỗ trợ nếu cần kiểm tra học phí.';
  else if (session.isPayoutReleased) reason = 'Học phí đã giải ngân. Liên hệ hỗ trợ để được hướng dẫn.';
  else if (session.status !== 'AwaitingPayout' || new Date(session.endAt).getTime() > now) reason = 'Bạn có thể báo cáo khi buổi học bắt đầu thời hạn phản hồi.';
  else if (!Number.isFinite(Date.parse(session.gracePeriodEndsAt))) reason = 'Chưa xác định được thời hạn phản hồi. Vui lòng tải lại buổi học hoặc liên hệ hỗ trợ.';
  else if (Date.parse(session.gracePeriodEndsAt) <= now) reason = 'Buổi học không còn thời hạn nhận khiếu nại mới. Liên hệ hỗ trợ để được hướng dẫn.';
  return { canCreate: !reason, href: reason ? null : `/student/disputes/new?sessionId=${encodeURIComponent(session.id)}`, label: 'Báo cáo / khiếu nại', reason };
}
