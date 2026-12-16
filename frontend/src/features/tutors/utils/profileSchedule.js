import dayjs from 'dayjs';
import utc from 'dayjs/plugin/utc.js';
import timezone from 'dayjs/plugin/timezone.js';
import { TEACHING_ZONE, sessionTime, teachingWeek, vietnamDay } from '../../sessions/utils/tutorSchedule.js';

dayjs.extend(utc);
dayjs.extend(timezone);

export const PROFILE_SHIFTS = [
  { key: 'morning', label: 'Sáng', period: '08:00 - 12:00', startHour: 0, endHour: 12 },
  { key: 'afternoon', label: 'Chiều', period: '13:30 - 17:30', startHour: 12, endHour: 18 },
  { key: 'evening', label: 'Tối', period: '18:30 - 21:30', startHour: 18, endHour: 24 },
];

/**
 * Computes the shift state for a Vietnam calendar day (YYYY-MM-DD) using
 * half-open interval overlap [slotStart, slotEnd) ∩ [shiftStart, shiftEnd) in Asia/Ho_Chi_Minh.
 */
export function getProfileShiftState(dayKey, isPast, busySlots, shift) {
  if (isPast) {
    return { status: 'past', label: 'Đã qua' };
  }

  const dayStart = dayjs.tz(`${dayKey}T00:00:00`, TEACHING_ZONE);
  const shiftStartMs = dayStart.add(shift.startHour, 'hour').valueOf();
  const shiftEndMs = dayStart.add(shift.endHour, 'hour').valueOf();

  const overlapping = (Array.isArray(busySlots) ? busySlots : [])
    .map((slot) => ({
      startMs: sessionTime(slot.startAt),
      endMs: sessionTime(slot.endAt),
    }))
    .filter((slot) => Number.isFinite(slot.startMs) && Number.isFinite(slot.endMs)
      && slot.startMs < shiftEndMs && shiftStartMs < slot.endMs)
    .sort((a, b) => a.startMs - b.startMs);

  if (overlapping.length > 0) {
    const times = overlapping.map((slot) =>
      `${dayjs(slot.startMs).tz(TEACHING_ZONE).format('HH:mm')} - ${dayjs(slot.endMs).tz(TEACHING_ZONE).format('HH:mm')}`);
    return {
      status: 'busy',
      label: 'Có lịch học',
      time: times.join(', '),
    };
  }

  return { status: 'available', label: 'Trống lịch' };
}

export function buildProfileWeekDays(busySlots, weekOffset = 0, now = Date.now()) {
  const todayKey = vietnamDay(now);
  const anchorDay = dayjs.utc(`${todayKey}T00:00:00Z`).add(weekOffset * 7, 'day').format('YYYY-MM-DD');
  const weekDays = teachingWeek(anchorDay);

  return weekDays.map((dayKey, i) => ({
    dayKey,
    dayName: i === 6 ? 'CN' : `Thứ ${i + 2}`,
    formattedDate: dayjs.utc(`${dayKey}T00:00:00Z`).format('DD/MM'),
    isToday: dayKey === todayKey,
    isPast: dayKey < todayKey,
    slots: busySlots,
  }));
}
