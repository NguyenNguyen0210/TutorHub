import test from 'node:test';
import assert from 'node:assert/strict';
import { QueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../src/shared/api/api.js';
import { studentWalletKeys, invalidateStudentWallet } from '../src/features/student-wallets/hooks/useStudentWallet.js';
import { tutorWalletKeys, invalidateTutorWallet } from '../src/features/tutor-wallets/hooks/useTutorWallet.js';
import { enrollmentKeys } from '../src/features/enrollments/hooks/useMyEnrollments.js';
import {
  bookingKeys,
  invalidateAfterBookingCreated,
  invalidateAfterBookingCancelled,
  invalidateAfterBookingPaid,
  invalidateAfterEnrollmentCancelled,
} from '../src/features/bookings/utils/bookingQueries.js';
import { walletService } from '../src/features/tutor-wallets/api/wallet.service.js';
import { enrollmentService } from '../src/features/enrollments/api/enrollment.service.js';
import { bookingService } from '../src/features/bookings/api/booking.service.js';
import { chatService } from '../src/features/conversations/api/chat.service.js';

function createClient() {
  return new QueryClient({
    defaultOptions: { queries: { staleTime: 60000 } },
  });
}

test('invalidateStudentWallet marks balance and all history tabs stale only for the acting student', async () => {
  const client = createClient();
  const aBalance = studentWalletKeys.balance('student-a');
  const aStatement = studentWalletKeys.history('student-a', 'statement', 1, null, null);
  const aWithdrawals = studentWalletKeys.history('student-a', 'withdrawals', 1, 'w-1', null);
  const bBalance = studentWalletKeys.balance('student-b');
  const bStatement = studentWalletKeys.history('student-b', 'statement', 1, null, null);

  for (const key of [aBalance, aStatement, aWithdrawals, bBalance, bStatement]) {
    client.setQueryData(key, { ok: true });
  }

  await invalidateStudentWallet(client, 'student-a');

  for (const key of [aBalance, aStatement, aWithdrawals]) {
    assert.equal(client.getQueryState(key).isInvalidated, true);
  }
  for (const key of [bBalance, bStatement]) {
    assert.equal(client.getQueryState(key).isInvalidated, false);
  }
});

test('invalidateTutorWallet marks balance, recent withdrawals, and full history stale without touching payout account or other tutors', async () => {
  const client = createClient();
  const aBalance = tutorWalletKeys.balance('tutor-a');
  const aRecent = tutorWalletKeys.history('tutor-a', 'withdrawals', 1, 5, null);
  const aStatement = tutorWalletKeys.history('tutor-a', 'statement', 1, 15, 'tx-1');
  const aPayout = tutorWalletKeys.payoutAccount('tutor-a');
  const bBalance = tutorWalletKeys.balance('tutor-b');

  for (const key of [aBalance, aRecent, aStatement, aPayout, bBalance]) {
    client.setQueryData(key, { ok: true });
  }

  await invalidateTutorWallet(client, 'tutor-a');

  for (const key of [aBalance, aRecent, aStatement]) {
    assert.equal(client.getQueryState(key).isInvalidated, true);
  }
  for (const key of [aPayout, bBalance]) {
    assert.equal(client.getQueryState(key).isInvalidated, false);
  }
});

test('invalidateAfterBookingPaid refreshes wallet, booking detail, booking list, enrollments, and schedule for the payer', async () => {
  const client = createClient();
  const keysToInvalidate = [
    studentWalletKeys.balance('student-a'),
    studentWalletKeys.history('student-a', 'payments', 1, null, null),
    bookingKeys.list('student-a', 'all', 1),
    bookingKeys.detail('student-a', 'booking-1'),
    enrollmentKeys.list('student-a'),
    ['student-schedule', 'student-a', 'all', '2026-12-01', '2026-12-07'],
  ];
  const untouchedKeys = [
    bookingKeys.detail('student-a', 'booking-2'),
    studentWalletKeys.balance('student-b'),
    enrollmentKeys.list('student-b'),
  ];

  for (const key of [...keysToInvalidate, ...untouchedKeys]) {
    client.setQueryData(key, { ok: true });
  }

  await invalidateAfterBookingPaid(client, 'student-a', 'booking-1');

  for (const key of keysToInvalidate) {
    assert.equal(client.getQueryState(key).isInvalidated, true);
  }
  for (const key of untouchedKeys) {
    assert.equal(client.getQueryState(key).isInvalidated, false);
  }
});

test('booking creation and cancellation invalidate both list and matching detail without touching other bookings', async () => {
  const client = createClient();
  const listKey = bookingKeys.list('student-a', 'Holding', 1);
  const detail1 = bookingKeys.detail('student-a', 'booking-1');
  const detail2 = bookingKeys.detail('student-a', 'booking-2');
  const otherUser = bookingKeys.list('student-b', 'Holding', 1);

  for (const key of [listKey, detail1, detail2, otherUser]) {
    client.setQueryData(key, { ok: true });
  }

  await invalidateAfterBookingCreated(client, 'student-a', 'booking-1');
  assert.equal(client.getQueryState(listKey).isInvalidated, true);
  assert.equal(client.getQueryState(detail1).isInvalidated, true);
  assert.equal(client.getQueryState(detail2).isInvalidated, false);
  assert.equal(client.getQueryState(otherUser).isInvalidated, false);

  client.setQueryData(listKey, { ok: 2 });
  client.setQueryData(detail1, { ok: 2 });
  await invalidateAfterBookingCancelled(client, 'student-a', 'booking-1');
  assert.equal(client.getQueryState(listKey).isInvalidated, true);
  assert.equal(client.getQueryState(detail1).isInvalidated, true);
  assert.equal(client.getQueryState(detail2).isInvalidated, false);
});

test('invalidateAfterEnrollmentCancelled invalidates role wallet, enrollments, schedule, and respects skipDetail', async () => {
  const client = createClient();
  const studentKeys = [
    enrollmentKeys.list('student-a'),
    enrollmentKeys.detail('student-a', 'enr-1'),
    ['student-schedule', 'student-a', 'all', 'a', 'b'],
    studentWalletKeys.balance('student-a'),
    studentWalletKeys.history('student-a', 'statement', 1, null, null),
  ];
  for (const key of studentKeys) client.setQueryData(key, { ok: true });

  await invalidateAfterEnrollmentCancelled(client, 'student-a', 'enr-1', { isTutor: false, skipDetail: true });
  assert.equal(client.getQueryState(enrollmentKeys.detail('student-a', 'enr-1')).isInvalidated, false);
  for (const key of studentKeys.filter(k => k !== studentKeys[1])) {
    assert.equal(client.getQueryState(key).isInvalidated, true);
  }

  await invalidateAfterEnrollmentCancelled(client, 'student-a', 'enr-1', { isTutor: false, skipDetail: false });
  assert.equal(client.getQueryState(enrollmentKeys.detail('student-a', 'enr-1')).isInvalidated, true);

  const tutorBalance = tutorWalletKeys.balance('tutor-a');
  const tutorList = enrollmentKeys.list('tutor-a');
  client.setQueryData(tutorBalance, { ok: true });
  client.setQueryData(tutorList, { ok: true });
  await invalidateAfterEnrollmentCancelled(client, 'tutor-a', 'enr-2', { isTutor: true });
  assert.equal(client.getQueryState(tutorBalance).isInvalidated, true);
  assert.equal(client.getQueryState(tutorList).isInvalidated, true);
});

test('walletService forwards recordId and AbortSignal for tutor wallet queries', async t => {
  const controller = new globalThis.AbortController();
  const calls = [];
  t.mock.method(api, 'get', async (path, options) => {
    calls.push({ path, options });
    return { items: [], totalCount: 0 };
  });

  await walletService.getMyWallet({ signal: controller.signal });
  await walletService.getPayoutAccount({ signal: controller.signal });
  await walletService.getWithdrawals({ pageNumber: 1, pageSize: 15, recordId: 'w-99', signal: controller.signal });
  await walletService.getWalletStatement({ pageNumber: 1, pageSize: 15, recordId: 'tx-42', signal: controller.signal });

  assert.equal(calls[0].path, '/wallets/me');
  assert.equal(calls[0].options.signal, controller.signal);
  assert.equal(calls[1].path, '/wallets/me/payout-account');
  assert.equal(calls[1].options.signal, controller.signal);
  assert.equal(calls[2].path, '/wallets/me/withdrawals');
  assert.deepEqual(calls[2].options.params, { pageNumber: 1, pageSize: 15, recordId: 'w-99' });
  assert.equal(calls[2].options.signal, controller.signal);
  assert.equal(calls[3].path, '/wallets/me/statement');
  assert.deepEqual(calls[3].options.params, { pageNumber: 1, pageSize: 15, recordId: 'tx-42' });
  assert.equal(calls[3].options.signal, controller.signal);
});

test('enrollmentService and bookingService forward AbortSignal and do not fallback on aborted detail reads', async t => {
  const controller = new globalThis.AbortController();
  const calls = [];
  t.mock.method(api, 'get', async (path, options) => {
    calls.push({ path, options });
    if (path === '/enrollments/enr-cancel') {
      controller.abort();
      throw new ApiError('canceled', { status: 0, code: 'ERR_CANCELED' });
    }
    return { items: [], hasNextPage: false };
  });

  await enrollmentService.getAllMyEnrollments({ signal: controller.signal });
  await bookingService.getMyBookings({ status: 'Holding', pageNumber: 2, pageSize: 10, signal: controller.signal });
  await assert.rejects(
    enrollmentService.getEnrollmentForDisplay('enr-cancel', { allowSummaryOnly: true, signal: controller.signal }),
    { code: 'ERR_CANCELED' },
  );

  assert.equal(calls[0].path, '/enrollments');
  assert.equal(calls[0].options.signal, controller.signal);
  assert.equal(calls[1].path, '/bookings');
  assert.equal(calls[1].options.signal, controller.signal);
  assert.equal(calls.length, 3);
});

test('bookingService.createBooking and chatService.sendMessage omit Idempotency-Key headers', async t => {
  const posts = [];
  t.mock.method(api, 'post', async (path, body, options) => {
    posts.push({ path, body, options });
    return { id: 'created-id' };
  });

  await bookingService.createBooking('svc-1');
  await chatService.sendMessage('conv-1', 'Xin chao');

  assert.equal(posts.length, 2);
  assert.deepEqual(posts[0], { path: '/bookings', body: { serviceId: 'svc-1' }, options: undefined });
  assert.deepEqual(posts[1], {
    path: '/conversations/conv-1/messages',
    body: { content: 'Xin chao' },
    options: { errorPresentation: 'local' },
  });
});
