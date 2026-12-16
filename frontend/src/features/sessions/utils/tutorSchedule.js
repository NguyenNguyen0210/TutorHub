import dayjs from 'dayjs';
import utc from 'dayjs/plugin/utc.js';
import timezone from 'dayjs/plugin/timezone.js';
import { MIN_NOTICE_HOURS } from './scheduling.js';

dayjs.extend(utc);
dayjs.extend(timezone);

export const TEACHING_ZONE = 'Asia/Ho_Chi_Minh';
export const MINIMUM_NOTICE_HOURS = MIN_NOTICE_HOURS;

// API timestamps without an offset are UTC, just like formatDateTime().
export function sessionTime(value) {
  if (!value) return NaN;
  if (typeof value === 'number') return Number.isFinite(value) ? value : NaN;
  const normalized = /(?:Z|[+-]\d{2}:\d{2})$/i.test(value) ? value : `${value}Z`;
  const parsed = dayjs.utc(normalized);
  return parsed.isValid() ? parsed.valueOf() : NaN;
}

export function vietnamDay(value = Date.now()) {
  const time = typeof value === 'string' ? sessionTime(value) : value;
  return Number.isFinite(time) ? dayjs(time).tz(TEACHING_ZONE).format('YYYY-MM-DD') : '';
}

export function validCalendarDay(value) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value || '')) return false;
  const parsed = dayjs.utc(value, 'YYYY-MM-DD');
  return parsed.isValid() && parsed.format('YYYY-MM-DD') === value;
}

export function shiftDay(value, days) {
  return dayjs.utc(`${value}T00:00:00Z`).add(days, 'day').format('YYYY-MM-DD');
}

export function teachingWeek(day) {
  const weekday = dayjs.utc(`${day}T00:00:00Z`).day();
  const start = shiftDay(day, -((weekday + 6) % 7));
  return Array.from({ length: 7 }, (_, index) => shiftDay(start, index));
}

export const minTeachingStart = (now = Date.now()) =>
  dayjs(now).tz(TEACHING_ZONE).add(MINIMUM_NOTICE_HOURS, 'hour').add(5, 'minute').format('YYYY-MM-DDTHH:mm');

export function schedulingItem(sessionId, localValue, durationMinutes) {
  if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(localValue || '')) {
    throw new Error('Vui lòng chọn ngày giờ hợp lệ.');
  }
  const parsed = dayjs.tz(`${localValue}:00`, TEACHING_ZONE);
  if (!parsed.isValid() || parsed.format('YYYY-MM-DDTHH:mm') !== localValue) {
    throw new Error('Vui lòng chọn ngày giờ hợp lệ.');
  }
  const duration = Number(durationMinutes) || 60;
  return {
    sessionId,
    startAt: parsed.utc().toISOString(),
    endAt: parsed.add(duration, 'minute').utc().toISOString(),
  };
}

export function classifyTeachingSessions(sessions, now = Date.now()) {
  const upcoming = [], past = [];
  sessions.filter(session => session.status === 'Scheduled').forEach(session => {
    const start = sessionTime(session.startAt);
    const end = sessionTime(session.endAt) || start + Number(session.durationMinutes || 0) * 60000;
    if (!Number.isFinite(start) || !Number.isFinite(end)) return;
    (end <= now ? past : upcoming).push(session);
  });
  upcoming.sort((a, b) => sessionTime(a.startAt) - sessionTime(b.startAt));
  past.sort((a, b) => sessionTime(b.startAt) - sessionTime(a.startAt));
  return { upcoming, past };
}

export function unscheduledGroups(enrollments, sessions) {
  const byClass = new Map();
  sessions.filter(session => session.status === 'Unscheduled').forEach(session => {
    if (!byClass.has(session.enrollmentId)) byClass.set(session.enrollmentId, []);
    byClass.get(session.enrollmentId).push(session);
  });
  return enrollments.filter(enrollment => enrollment.status === 'Active' && byClass.has(enrollment.id))
    .map(enrollment => ({ ...enrollment, unscheduledSessions: byClass.get(enrollment.id).sort((a, b) => a.sessionNumber - b.sessionNumber) }))
    .sort((a, b) => (a.studentName || '').localeCompare(b.studentName || '', 'vi') || a.id.localeCompare(b.id));
}

export function scheduleReturn(state) {
  const value = state?.scheduleReturn;
  return typeof value === 'string' && /^\/tutor\/schedule(?:\?[^#]*)?$/.test(value) ? value : null;
}
