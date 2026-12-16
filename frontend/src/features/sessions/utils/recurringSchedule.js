import dayjs from 'dayjs';
import utc from 'dayjs/plugin/utc.js';
import timezone from 'dayjs/plugin/timezone.js';
import { TEACHING_ZONE, sessionTime, shiftDay, validCalendarDay } from './tutorSchedule.js';
import { assertMinNotice } from './scheduling.js';

dayjs.extend(utc);
dayjs.extend(timezone);

export const MAX_PREVIEW_SIZE = 100;

export function recurringDates(startDay, time, weekdays, count) {
  const days = [...new Set(weekdays)].filter(day => Number.isInteger(day) && day >= 1 && day <= 7);
  if (!validCalendarDay(startDay) || !/^([01]\d|2[0-3]):[0-5]\d$/.test(time) || !days.length || !Number.isInteger(count) || count < 1 || count > MAX_PREVIEW_SIZE) return [];
  const result = [];
  for (let offset = 0; result.length < count; offset += 1) {
    const day = shiftDay(startDay, offset);
    const weekday = dayjs.utc(`${day}T00:00:00Z`).day() || 7;
    if (days.includes(weekday)) result.push(`${day}T${time}`);
  }
  return result;
}

export function scheduleConflicts(items, existing, now = Date.now(), drafts = []) {
  const errors = {};
  const overlap = (a, b) => sessionTime(a.startAt) < sessionTime(b.endAt) && sessionTime(b.startAt) < sessionTime(a.endAt);
  const display = value => dayjs(sessionTime(value)).tz(TEACHING_ZONE).format('HH:mm');
  for (const item of items) {
    const noticeError = assertMinNotice(item.startAt, now);
    if (noticeError) {
      errors[item.sessionId] = noticeError;
      continue;
    }
    const conflict = existing.find(session => session.status === 'Scheduled' && session.id !== item.sessionId && overlap(item, session));
    if (conflict) { errors[item.sessionId] = `Bạn đã có lịch từ ${display(conflict.startAt)} đến ${display(conflict.endAt)}. Vui lòng chọn thời gian khác.`; continue; }
    if ([...items, ...drafts].some(other => other.sessionId !== item.sessionId && overlap(item, other))) errors[item.sessionId] = 'Thời gian bị trùng với một buổi khác trong lịch đang chọn. Kiểm tra cả các lớp khác đang nhập lịch.';
  }
  return errors;
}
