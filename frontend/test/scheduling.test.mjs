import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { recurringDates, scheduleConflicts } from '../src/features/sessions/utils/recurringSchedule.js';
import * as scheduling from '../src/features/sessions/utils/scheduling.js';
import { classifyTeachingSessions, minTeachingStart, schedulingItem, sessionTime, teachingWeek, unscheduledGroups, validCalendarDay, vietnamDay, scheduleReturn } from '../src/features/sessions/utils/tutorSchedule.js';
import { tutorSessionPermissions } from '../src/features/sessions/utils/tutorSessionDetail.js';
import { PROFILE_SHIFTS, buildProfileWeekDays, getProfileShiftState } from '../src/features/tutors/utils/profileSchedule.js';

describe('recurringSchedule', () => {
  test('preview supports 100 dates while each save covers at most 50 filled drafts', () => {
    const dates = recurringDates('2026-11-03', '18:00', [2, 5], 100);
    assert.equal(dates.length, 100);
    assert.deepEqual(recurringDates('2026-11-03', '18:00', [2], 101), []);
    const sessions = Array.from({ length: 101 }, (_, id) => ({ id }));
    const values = Object.fromEntries(dates.map((date, i) => [i + 1, date]));
    for (const [count, sizes] of [[0, []], [1, [1]], [49, [49]], [50, [50]], [51, [50, 1]], [100, [50, 50]]]) {
      const batches = scheduling.scheduleBatches(sessions.slice(0, count + 1), values);
      assert.deepEqual(batches.map(group => group.length), sizes);
      assert.deepEqual(batches.flat(), sessions.slice(1, count + 1));
    }
    const [, second] = scheduling.scheduleBatches(sessions, values);
    const remaining = scheduling.removeSavedDrafts(values, second.map(({ id }) => ({ sessionId: id })));
    assert.equal(Object.keys(values).length, 100);
    assert.deepEqual(Object.values(remaining), dates.slice(0, 50));
    assert.deepEqual(scheduling.scheduleBatches(sessions, remaining), [sessions.slice(1, 51)]);
  });
  test('weekly rules create concrete ordered dates without touching any confirmed session', () => {
    assert.deepEqual(recurringDates('2026-11-03', '18:00', [2,5], 4), ['2026-11-03T18:00', '2026-11-06T18:00', '2026-11-10T18:00', '2026-11-13T18:00']);
    assert.deepEqual(recurringDates('2026-11-03', '18:00', [], 4), []);
    assert.deepEqual(recurringDates('2026-11-03', '25:00', [2], 4), []);
  });
  test('conflict checks catch overlaps within a batch and against confirmed sessions while allowing adjacent times', () => {
    const now = Date.parse('2026-11-01T00:00:00Z');
    const a = { sessionId: 'a', startAt: '2026-11-03T11:00:00Z', endAt: '2026-11-03T12:30:00Z' };
    const b = { sessionId: 'b', startAt: '2026-11-03T12:00:00Z', endAt: '2026-11-03T13:30:00Z' };
    assert.deepEqual(Object.keys(scheduleConflicts([a,b], [], now)).sort(), ['a','b']);
    assert.ok(scheduleConflicts([a], [{ id:'x', status:'Scheduled', startAt:b.startAt, endAt:b.endAt }], now).a);
    assert.deepEqual(scheduleConflicts([a], [{ id:'x', status:'Scheduled', startAt:a.endAt, endAt:b.endAt }], now), {});
    assert.ok(scheduleConflicts([a], [], Date.parse(a.startAt) - 3600000).a);
  });

  test('drafts from other contracts conflict without blocking adjacent times or the same session', () => {
    const now = Date.parse('2026-11-01T00:00:00Z');
    const first = { sessionId: 'class-a-1', startAt: '2026-11-03T11:00:00Z', endAt: '2026-11-03T12:30:00Z' };
    const other = { sessionId: 'class-b-1', startAt: '2026-11-03T12:00:00Z', endAt: '2026-11-03T13:30:00Z' };
    assert.ok(scheduleConflicts([first], [], now, [other])[first.sessionId]);
    assert.ok(scheduleConflicts([other], [], now, [first])[other.sessionId]);
    assert.deepEqual(scheduleConflicts([first], [], now, [first]), {});
    assert.deepEqual(scheduleConflicts([first], [], now, [{ ...other, startAt: first.endAt }]), {});
  });

  test('assertMinNotice and scheduleConflicts share the same MIN_NOTICE_HOURS rule', () => {
    const now = Date.UTC(2026, 11, 15, 10, 0, 0);
    const tooSoon = new Date(now + (scheduling.MIN_NOTICE_HOURS * 60 - 1) * 60 * 1000).toISOString();
    const validStart = new Date(now + (scheduling.MIN_NOTICE_HOURS * 60 + 10) * 60 * 1000).toISOString();
    const validEnd = new Date(now + (scheduling.MIN_NOTICE_HOURS * 60 + 70) * 60 * 1000).toISOString();

    const expectedError = scheduling.assertMinNotice(tooSoon, now);
    assert.ok(expectedError);
    const conflicts = scheduleConflicts(
      [{ sessionId: 's-1', startAt: tooSoon, endAt: validEnd }],
      [],
      now,
      [],
    );
    assert.equal(conflicts['s-1'], expectedError);

    const okConflicts = scheduleConflicts(
      [{ sessionId: 's-2', startAt: validStart, endAt: validEnd }],
      [],
      now,
      [],
    );
    assert.deepEqual(okConflicts, {});
  });
});

describe('tutorSchedule', () => {
  test('calendar handles UTC and offset-less API timestamps consistently in Vietnam', () => {
    assert.equal(sessionTime('2026-11-02T20:35:00'), sessionTime('2026-11-02T20:35:00Z'));
    assert.equal(vietnamDay('2026-11-02T20:35:00Z'), '2026-11-03');
    assert.equal(vietnamDay('2026-11-02T16:59:00Z'), '2026-11-02');
    const item = schedulingItem('session', '2026-11-03T03:35', 90);
    assert.equal(item.startAt, '2026-11-02T20:35:00.000Z');
    assert.equal(item.endAt, '2026-11-02T22:05:00.000Z');
    assert.equal(minTeachingStart(Date.parse('2026-11-02T20:00:00Z')), '2026-11-03T05:05');
    assert.throws(() => schedulingItem('session', '2026-02-30T08:00', 90));
    assert.throws(() => schedulingItem('session', '', 90));
  });

  test('ongoing remains visible until end time, ended scheduled sessions move out of upcoming', () => {
    const now = Date.parse('2026-11-03T05:00:00Z');
    const sessions = [
      { id: 'past', status: 'Scheduled', startAt: '2026-11-03T03:00:00Z', endAt: '2026-11-03T04:00:00Z' },
      { id: 'ongoing', status: 'Scheduled', startAt: '2026-11-03T04:30:00Z', durationMinutes: 60 },
      { id: 'future', status: 'Scheduled', startAt: '2026-11-03T07:00:00Z', endAt: '2026-11-03T08:00:00Z' },
      { id: 'cancelled', status: 'Cancelled', startAt: '2026-11-03T07:00:00Z' },
      { id: 'completed', status: 'Completed', startAt: '2026-11-03T07:00:00Z' },
    ];
    assert.deepEqual(classifyTeachingSessions(sessions, now).upcoming.map(item => item.id), ['ongoing', 'future']);
    assert.deepEqual(classifyTeachingSessions(sessions, now).past.map(item => item.id), ['past']);
    assert.ok(classifyTeachingSessions(sessions, now + 30 * 60000).past.some(item => item.id === 'ongoing'));
  });

  test('week navigation crosses month/year boundaries and rejects malformed dates', () => {
    assert.deepEqual(teachingWeek('2027-01-01'), ['2026-12-28', '2026-12-29', '2026-12-30', '2026-12-31', '2027-01-01', '2027-01-02', '2027-01-03']);
    for (const value of ['', 'abc', '2026-99-99', '2026-02-30']) assert.equal(validCalendarDay(value), false);
    assert.equal(validCalendarDay('2028-02-29'), true);
  });

  test('unscheduled groups preserve distinct contracts and sort next sessions without including closed classes', () => {
    const contracts = ['a', 'b', 'c'].map(id => ({ id, studentName: 'Same name', status: id === 'c' ? 'Completed' : 'Active' }));
    const sessions = [{ enrollmentId: 'a', sessionNumber: 3, status: 'Unscheduled' }, { enrollmentId: 'a', sessionNumber: 1, status: 'Unscheduled' }, { enrollmentId: 'b', sessionNumber: 1, status: 'Unscheduled' }, { enrollmentId: 'c', sessionNumber: 1, status: 'Unscheduled' }];
    const groups = unscheduledGroups(contracts, sessions);
    assert.equal(groups.length, 2);
    assert.deepEqual(groups[0].unscheduledSessions.map(session => session.sessionNumber), [1, 3]);
    assert.equal(groups[1].unscheduledSessions.length, 1);
  });

  test('return context accepts only the tutor schedule and preserves its complete query', () => {
    const url = '/tutor/schedule?tab=unscheduled&enrollmentId=a&group=a&view=week&date=2026-11-03';
    assert.equal(scheduleReturn({ scheduleReturn: url }), url);
    for (const value of ['https://evil.test', '//evil.test', '/tutor/schedule/other', '/student/schedule']) assert.equal(scheduleReturn({ scheduleReturn: value }), null);
  });
});

describe('tutorSessionDetail', () => {
  const now = Date.parse('2026-11-03T05:00:00Z');
  const active = { status: 'Active' };
  test('records follow the completed-only, write-once backend policy', () => {
    for (const status of ['Unscheduled', 'Scheduled', 'AwaitingPayout', 'Cancelled']) assert.equal(tutorSessionPermissions({ status }, active, null, now).canCreateRecord, false);
    assert.equal(tutorSessionPermissions({ status: 'Completed' }, active, null, now).canCreateRecord, true);
    assert.equal(tutorSessionPermissions({ status: 'Completed' }, active, { content: 'Saved' }, now).canCreateRecord, false);
  });
  test('scheduling respects active contracts and 2h notice while recognizing the actual time window', () => {
    assert.equal(tutorSessionPermissions({ status: 'Unscheduled' }, active, null, now).canSchedule, true);
    assert.equal(tutorSessionPermissions({ status: 'Unscheduled' }, { status: 'Cancelled' }, null, now).canSchedule, false);
    const future = { status: 'Scheduled', startAt: '2026-11-03T07:00:00Z', endAt: '2026-11-03T08:30:00Z' };
    assert.equal(tutorSessionPermissions(future, active, null, now).canSchedule, true);
    assert.equal(tutorSessionPermissions(future, active, null, now + 1).canSchedule, false);
    const current = tutorSessionPermissions(future, active, null, now + 2.5 * 3600000);
    assert.equal(current.currentWindow, true);
    assert.equal(current.canSchedule, false);
    assert.equal(tutorSessionPermissions(future, active, null, now + 4 * 3600000).pastWindow, true);
  });
});

describe('profileSchedule', () => {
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
});
