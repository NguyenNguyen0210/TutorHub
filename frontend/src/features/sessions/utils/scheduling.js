/**
 * Quy định xếp lịch & dời lịch: phải báo trước tối thiểu 2 giờ.
 */

export const MIN_NOTICE_HOURS = 2;
export const MAX_BATCH_SIZE = 50;

export function validateBatchSize(items) {
  if (!Array.isArray(items) || !items.length) {
    throw new RangeError('Vui lòng chọn thời gian cho ít nhất một buổi học.');
  }
  if (items.length > MAX_BATCH_SIZE) {
    throw new RangeError(`Mỗi lần chỉ có thể xếp lịch tối đa ${MAX_BATCH_SIZE} buổi.`);
  }
}

// Keep session order, even when the tutor fills the dates out of order.
export function scheduleBatches(sessions, values) {
  const filled = sessions.filter(session => values[session.id]);
  const batches = [];
  for (let i = 0; i < filled.length; i += MAX_BATCH_SIZE) {
    batches.push(filled.slice(i, i + MAX_BATCH_SIZE));
  }
  return batches;
}

export function removeSavedDrafts(values, items) {
  const remaining = { ...values };
  for (const { sessionId } of items) delete remaining[sessionId];
  return remaining;
}

/** Chuỗi `datetime-local` tối thiểu: now + 2h (+5 phút đệm cho trễ thao tác). */
export function getMinNoticeDateTimeLocal() {
  const minDate = new Date(
    Date.now() + MIN_NOTICE_HOURS * 60 * 60 * 1000 + 5 * 60 * 1000
  );
  const year = minDate.getFullYear();
  const month = String(minDate.getMonth() + 1).padStart(2, '0');
  const day = String(minDate.getDate()).padStart(2, '0');
  const hours = String(minDate.getHours()).padStart(2, '0');
  const minutes = String(minDate.getMinutes()).padStart(2, '0');
  return `${year}-${month}-${day}T${hours}:${minutes}`;
}

/**
 * Kiểm tra một mốc bắt đầu có đủ thời gian báo trước không.
 * @param {Date|string|number} startAt
 * @returns {string|null} thông báo lỗi tiếng Việt, hoặc `null` nếu hợp lệ.
 */
export function assertMinNotice(startAt, now = Date.now()) {
  const start = startAt instanceof Date ? startAt : new Date(startAt);
  if (Number.isNaN(start.getTime())) {
    return 'Thời gian bắt đầu không hợp lệ.';
  }
  if (start.getTime() < now + MIN_NOTICE_HOURS * 60 * 60 * 1000) {
    return `Lịch mới phải được xếp trước giờ bắt đầu ít nhất ${MIN_NOTICE_HOURS} giờ.`;
  }
  return null;
}
