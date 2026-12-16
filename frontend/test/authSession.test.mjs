import test from 'node:test';
import assert from 'node:assert/strict';
import {
  AUTH_STORAGE_KEYS,
  loadPersistedAuth,
  persistLogin,
  USER_KEY,
  TOKEN_KEY,
  REFRESH_KEY,
} from '../src/features/auth/store/authPersistence.js';
import { resolveSessionRevalidation } from '../src/features/auth/store/authSession.js';

function createMemoryStorage(initial = {}) {
  const map = new Map(Object.entries(initial));
  return {
    getItem(key) { return map.has(key) ? map.get(key) : null; },
    setItem(key, value) { map.set(key, String(value)); },
    removeItem(key) { map.delete(key); },
    snapshot() { return Object.fromEntries(map.entries()); },
  };
}

test('loadPersistedAuth recovers to guest state on corrupted JSON and clears only auth keys', () => {
  const storages = {
    local: createMemoryStorage({
      [USER_KEY]: '{corrupted-json',
      [TOKEN_KEY]: 'stale-token',
      [REFRESH_KEY]: 'stale-refresh',
      tutorhub_sidebar_collapsed: '1',
    }),
    session: createMemoryStorage({
      [USER_KEY]: 'also-bad',
      unrelated_key: 'keep-me',
    }),
  };

  const result = loadPersistedAuth(storages);
  assert.deepEqual(result, { user: null, accessToken: null, refreshToken: null, rememberMe: false });

  for (const key of AUTH_STORAGE_KEYS) {
    assert.equal(storages.local.getItem(key), null);
    assert.equal(storages.session.getItem(key), null);
  }
  assert.equal(storages.local.getItem('tutorhub_sidebar_collapsed'), '1');
  assert.equal(storages.session.getItem('unrelated_key'), 'keep-me');
});

test('loadPersistedAuth recovers safely when stored user JSON is non-object or missing role', () => {
  for (const badValue of ['"just-a-string"', '[1,2,3]', '{"id":"123"}']) {
    const storages = {
      local: createMemoryStorage({ [USER_KEY]: badValue, [TOKEN_KEY]: 'tok' }),
      session: createMemoryStorage(),
    };
    const result = loadPersistedAuth(storages);
    assert.equal(result.user, null);
    assert.equal(result.accessToken, null);
  }
});

test('loadPersistedAuth loads valid persisted session and rememberMe flag', () => {
  const storages = { local: createMemoryStorage(), session: createMemoryStorage() };
  persistLogin({ id: 'u1', role: 'Tutor' }, { accessToken: 'acc', refreshToken: 'ref' }, true, storages);
  const loaded = loadPersistedAuth(storages);
  assert.deepEqual(loaded, {
    user: { id: 'u1', role: 'Tutor' },
    accessToken: 'acc',
    refreshToken: 'ref',
    rememberMe: true,
  });
});

test('resolveSessionRevalidation ignores stale response after logout, account switch, or re-login', () => {
  const tutorA = { id: 'tutor-A', role: 'Tutor', fullName: 'Tutor A' };
  const studentB = { id: 'student-B', role: 'Student', fullName: 'Student B' };
  const tutorAReLogin = { id: 'tutor-A', role: 'Tutor', fullName: 'Tutor A' };

  // Account switched from Tutor A to Student B while A's /auth/me was in flight
  assert.deepEqual(
    resolveSessionRevalidation({
      userAtStart: tutorA,
      currentUser: studentB,
      serverUser: { id: 'tutor-A', role: 'Tutor', fullName: 'Tutor A', status: 'Suspended' },
    }),
    { action: 'ignore' }
  );

  // Logged out while /auth/me was in flight
  assert.deepEqual(
    resolveSessionRevalidation({
      userAtStart: tutorA,
      currentUser: null,
      serverUser: { id: 'tutor-A', role: 'Tutor', fullName: 'Tutor A' },
    }),
    { action: 'ignore' }
  );

  // Re-logged in as same user (different object reference)
  assert.deepEqual(
    resolveSessionRevalidation({
      userAtStart: tutorA,
      currentUser: tutorAReLogin,
      serverUser: { id: 'tutor-A', role: 'Tutor', fullName: 'Tutor A' },
    }),
    { action: 'ignore' }
  );
});

test('resolveSessionRevalidation updates profile on same session (including after token refresh) and logs out when suspended', () => {
  const sessionUser = { id: 'tutor-A', role: 'Tutor', fullName: 'Old Name', avatarUrl: null };

  const updated = resolveSessionRevalidation({
    userAtStart: sessionUser,
    currentUser: sessionUser,
    serverUser: { id: 'tutor-A', role: 'Tutor', fullName: 'New Name', idProfile: 'tp-1', status: 'Active' },
  });
  assert.equal(updated.action, 'update');
  assert.equal(updated.user.fullName, 'New Name');
  assert.equal(updated.user.tutorProfileId, 'tp-1');

  const suspended = resolveSessionRevalidation({
    userAtStart: sessionUser,
    currentUser: sessionUser,
    serverUser: { id: 'tutor-A', role: 'Tutor', fullName: 'Old Name', status: 'Suspended' },
  });
  assert.deepEqual(suspended, { action: 'logout' });
});
