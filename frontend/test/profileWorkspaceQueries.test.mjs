import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { QueryClient } from '@tanstack/react-query';
import { api } from '../src/shared/api/api.js';
import { tutorService } from '../src/features/tutors/api/tutor.service.js';
import { sessionService } from '../src/features/sessions/api/session.service.js';
import { userService } from '../src/features/profile/api/user.service.js';
import { invalidateTutorReviewModeration, tutorKeys } from '../src/features/tutors/utils/tutorQueries.js';
import { enrollmentKeys } from '../src/features/enrollments/hooks/useMyEnrollments.js';
import { sessionKeys } from '../src/features/sessions/hooks/useMySessions.js';
import {
  invalidateAfterBookingPaid,
  invalidateAfterEnrollmentCancelled,
} from '../src/features/bookings/utils/bookingQueries.js';

test('invalidateTutorReviewModeration refreshes both reviews and profile stats only for the moderated tutor', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: 60000 } } });
  const tutorAProfile = tutorKeys.profile('tutor-a');
  const tutorAReviews = tutorKeys.reviews('tutor-a', 10);
  const tutorBProfile = tutorKeys.profile('tutor-b');
  const tutorBReviews = tutorKeys.reviews('tutor-b', 10);

  for (const key of [tutorAProfile, tutorAReviews, tutorBProfile, tutorBReviews]) {
    client.setQueryData(key, { ok: true });
  }

  await invalidateTutorReviewModeration(client, 'tutor-a');

  assert.equal(client.getQueryState(tutorAProfile).isInvalidated, true);
  assert.equal(client.getQueryState(tutorAReviews).isInvalidated, true);
  assert.equal(client.getQueryState(tutorBProfile).isInvalidated, false);
  assert.equal(client.getQueryState(tutorBReviews).isInvalidated, false);
});

test('session enrollment summary key stays isolated from full enrollment detail and booking/enrollment mutations refresh my-sessions', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: 60000 } } });
  assert.notDeepEqual(
    sessionKeys.enrollmentSummary('student-a', 'enr-1'),
    enrollmentKeys.detail('student-a', 'enr-1'),
  );

  const sessionsA = sessionKeys.list('student-a');
  const sessionsB = sessionKeys.list('student-b');
  client.setQueryData(sessionsA, []);
  client.setQueryData(sessionsB, []);

  await invalidateAfterBookingPaid(client, 'student-a', 'booking-1');
  assert.equal(client.getQueryState(sessionsA).isInvalidated, true);
  assert.equal(client.getQueryState(sessionsB).isInvalidated, false);

  client.setQueryData(sessionsA, [{ id: 's-1' }]);
  await invalidateAfterEnrollmentCancelled(client, 'student-a', 'enr-1');
  assert.equal(client.getQueryState(sessionsA).isInvalidated, true);
  assert.equal(client.getQueryState(sessionsB).isInvalidated, false);
});

test('tutor, session, and user GET services forward AbortSignal', async t => {
  const controller = new globalThis.AbortController();
  const calls = [];
  t.mock.method(api, 'get', async (url, options) => {
    calls.push({ url, options });
    return [];
  });

  await tutorService.getTutorById('t-1', { signal: controller.signal });
  await tutorService.getTutorReviews('t-1', 2, 10, { signal: controller.signal });
  await tutorService.getTutorBusySlots('t-1', { from: 'a', to: 'b' }, { signal: controller.signal });
  await tutorService.getMyServices({ signal: controller.signal });
  await tutorService.getMyServiceById('s-1', { signal: controller.signal });
  await tutorService.getMyTutorApplication({ signal: controller.signal });
  await sessionService.getMySessions({}, { signal: controller.signal });
  await sessionService.getSessionById('sess-1', { signal: controller.signal });
  await sessionService.getLearningRecord('sess-1', { signal: controller.signal });
  await userService.getMyProfile({ signal: controller.signal });
  await userService.getMyTutorProfile({ signal: controller.signal });

  assert.equal(calls.length, 11);
  for (const call of calls) {
    assert.equal(call.options.signal, controller.signal, `Missing signal for ${call.url}`);
  }
});

test('window.location.reload is not used for query retry outside ErrorBoundary', () => {
  const srcRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../src');
  const offenders = [];
  const walk = dir => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (/\.(js|jsx)$/.test(entry.name) && entry.name !== 'ErrorBoundary.jsx') {
        const text = fs.readFileSync(full, 'utf8');
        if (text.includes('window.location.reload')) offenders.push(path.relative(srcRoot, full));
      }
    }
  };
  walk(srcRoot);
  assert.deepEqual(offenders, []);
});
