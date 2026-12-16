import test from 'node:test';
import assert from 'node:assert/strict';
import { PROFILE_SHIFTS, buildProfileWeekDays, getProfileShiftState } from '../src/features/tutors/utils/profileSchedule.js';

const morning = PROFILE_SHIFTS.find(s => s.key === 'morning');
const afternoon = PROFILE_SHIFTS.find(s => s.key === 'afternoon');
const evening = PROFILE_SHIFTS.find(s => s.key === 'evening');

test('busy slot spanning two shifts marks both shifts as Có lịch học using half-open overlap', () => {
  // 11:00 - 14:00 Vietnam time (UTC+7) = 04:00Z - 07:00Z
  const slots = [{ startAt: '2026-11-03T04:00:00Z', endAt: '2026-11-03T07:00:00Z' }];

  const morningState = getProfileShiftState('2026-11-03', false, slots, morning);
  const afternoonState = getProfileShiftState('2026-11-03', false, slots, afternoon);
  const eveningState = getProfileShiftState('2026-11-03', false, slots, evening);

  assert.equal(morningState.status, 'busy');
  assert.equal(morningState.label, 'Có lịch học');
  assert.equal(morningState.time, '11:00 - 14:00');

  assert.equal(afternoonState.status, 'busy');
  assert.equal(afternoonState.label, 'Có lịch học');
  assert.equal(afternoonState.time, '11:00 - 14:00');

  assert.equal(eveningState.status, 'available');
});

test('adjacent slot ending at 12:00 VN does not overlap afternoon shift [12:00, 18:00)', () => {
  // 11:00 - 12:00 Vietnam time = 04:00Z - 05:00Z
  const slots = [{ startAt: '2026-11-03T04:00:00Z', endAt: '2026-11-03T05:00:00Z' }];

  assert.equal(getProfileShiftState('2026-11-03', false, slots, morning).status, 'busy');
  assert.equal(getProfileShiftState('2026-11-03', false, slots, afternoon).status, 'available');
});

test('UTC to Asia/Ho_Chi_Minh (UTC+7) midnight crossover marks both evening and next morning', () => {
  // 2026-11-02T16:30:00Z - 17:30:00Z = 23:30 (Nov 2) - 00:30 (Nov 3) in Asia/Ho_Chi_Minh
  const slots = [{ startAt: '2026-11-02T16:30:00Z', endAt: '2026-11-02T17:30:00Z' }];

  const nov2Evening = getProfileShiftState('2026-11-02', false, slots, evening);
  const nov3Morning = getProfileShiftState('2026-11-03', false, slots, morning);
  const nov3Afternoon = getProfileShiftState('2026-11-03', false, slots, afternoon);

  assert.equal(nov2Evening.status, 'busy');
  assert.equal(nov2Evening.time, '23:30 - 00:30');
  assert.equal(nov3Morning.status, 'busy');
  assert.equal(nov3Morning.time, '23:30 - 00:30');
  assert.equal(nov3Afternoon.status, 'available');
});

test('buildProfileWeekDays computes Vietnam calendar week consistently regardless of host UTC timezone', () => {
  // 2026-11-02T17:30:00Z is already 2026-11-03 00:30 in Asia/Ho_Chi_Minh (Tuesday)
  const days = buildProfileWeekDays([], 0, Date.parse('2026-11-02T17:30:00Z'));
  assert.equal(days.length, 7);
  assert.equal(days[0].dayKey, '2026-11-02');
  assert.equal(days[0].isPast, true);
  assert.equal(days[1].dayKey, '2026-11-03');
  assert.equal(days[1].isToday, true);
  assert.equal(days[1].isPast, false);
});
