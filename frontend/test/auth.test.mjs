import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { getAuthReturnUrl, resolveAuthRedirect, safeReturnUrl } from '../src/shared/utils/authRedirect.js';
import { AUTH_STORAGE_KEYS, loadPersistedAuth, persistLogin, USER_KEY, TOKEN_KEY, REFRESH_KEY } from '../src/features/auth/store/authPersistence.js';
import { resolveSessionRevalidation } from '../src/features/auth/store/authSession.js';
import { Buffer } from 'node:buffer';
import { URL } from 'node:url';
import { newPasswordLengthError } from '../src/shared/utils/passwordPolicy.js';
import { getResetEmailError } from '../src/features/auth/utils/resetEmail.js';
import { resolveGoogleClientId } from '../src/shared/config/constants.js';
import {
  ACCOUNT_LINK_REQUIRED_CODE,
  GOOGLE_REGISTRATION_REQUIRED_CODE,
  getGoogleAuthConflictAction,
} from '../src/features/auth/api/externalAuth.service.js';
import {
  buildGoogleAuthUrl,
  parseGoogleCallbackParams,
  validateGoogleCallback,
} from '../src/features/auth/utils/googleOAuthRedirect.js';

describe('authRedirect', () => {
  test('returnUrl accepts local paths with query/hash and rejects external URLs and auth loops', () => {
    assert.equal(safeReturnUrl('/tutors/123?package=456#reviews'), '/tutors/123?package=456#reviews');
    for (const value of ['https://example.com', '//example.com', '/\\example.com', '/auth/login?redirect=/', '/login', '/%61uth/login', '/\n/example.com', null]) {
      assert.equal(safeReturnUrl(value), null);
    }
  });

  test('all existing context formats retain query/hash, with explicit returnUrl taking priority', () => {
    assert.equal(getAuthReturnUrl({ state: { returnUrl: '/services/1', from: { pathname: '/student/wallet' } }, search: '?redirect=/tutors/2' }), '/services/1');
    assert.equal(getAuthReturnUrl({ state: { from: { pathname: '/student/bookings/1/checkout', search: '?trial=true', hash: '#pay' } } }), '/student/bookings/1/checkout?trial=true#pay');
    assert.equal(getAuthReturnUrl({ search: '?redirect=%2Ftutors%2F2%3Fpackage%3D3%23reviews' }), '/tutors/2?package=3#reviews');
    assert.equal(getAuthReturnUrl({ search: '?returnUrl=%2Fservices%2F1' }), '/services/1');
  });

  test('return context bypasses enrollment lookup, regardless of contract count', async () => {
    const destination = await resolveAuthRedirect('Student', '/services/1', {
      getEnrollments: () => { throw new Error('must not query'); },
    });
    assert.equal(destination, '/services/1');
  });

  test('zero contracts discovers tutors, any contract opens the desk, lookup failure preserves desk access', async () => {
    for (const [count, expected] of [[0, '/tutors'], [1, '/student/dashboard'], [12, '/student/dashboard']]) {
      assert.equal(await resolveAuthRedirect('Student', null, {
        getEnrollments: async (params) => {
          assert.deepEqual(params, { pageNumber: 1, pageSize: 1 });
          return { totalCount: count };
        },
      }), expected);
    }
    assert.equal(await resolveAuthRedirect('Student', '//example.com', {
      getEnrollments: async () => { throw new Error('offline'); },
    }), '/student/dashboard');
  });

  test('admin and tutor default destinations preserve onboarding rules', async () => {
    assert.equal(await resolveAuthRedirect('Admin', null, {}), '/admin/dashboard');
    assert.equal(await resolveAuthRedirect('Tutor', null, { getTutorApplication: async () => null }), '/tutor/application');
    assert.equal(await resolveAuthRedirect('Tutor', null, { getTutorApplication: async () => ({ status: 'Pending' }) }), '/tutor/dashboard');
    assert.equal(await resolveAuthRedirect('Tutor', null, { getTutorApplication: async () => { throw new Error('offline'); } }), '/tutor/dashboard');
  });

  test('incompatible role returnUrl falls back to role default while keeping public and shared routes', async () => {
    assert.equal(
      await resolveAuthRedirect('Student', '/admin/users', { getEnrollments: async () => ({ totalCount: 1 }) }),
      '/student/dashboard'
    );
    assert.equal(
      await resolveAuthRedirect('Tutor', '/student/wallet', { getTutorApplication: async () => ({ status: 'Approved' }) }),
      '/tutor/dashboard'
    );
    assert.equal(
      await resolveAuthRedirect('Tutor', '/admin/dashboard', { getTutorApplication: async () => ({ status: 'Approved' }) }),
      '/tutor/dashboard'
    );
    assert.equal(await resolveAuthRedirect('Admin', '/student/wallet', {}), '/admin/dashboard');
    assert.equal(await resolveAuthRedirect('Admin', '/tutor/services', {}), '/admin/dashboard');

    // Public & shared routes stay allowed with query & hash
    assert.equal(
      await resolveAuthRedirect('Student', '/tutors/123?tab=reviews#top', { getEnrollments: async () => ({ totalCount: 0 }) }),
      '/tutors/123?tab=reviews#top'
    );
    assert.equal(
      await resolveAuthRedirect('Student', '/tutor/application', { getEnrollments: async () => ({ totalCount: 0 }) }),
      '/tutor/application'
    );
    assert.equal(
      await resolveAuthRedirect('Admin', '/app/messages?conversationId=1', {}),
      '/app/messages?conversationId=1'
    );
  });
});

describe('authSession', () => {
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
});

describe('passwordPolicy', () => {
  test('new passwords retain the eight UTF-16 code unit minimum', () => {
    assert.match(newPasswordLengthError('1234567'), /8/);
    assert.equal(newPasswordLengthError('12345678'), '');
    assert.equal(newPasswordLengthError('😀'.repeat(4)), '');
  });

  test('72 UTF-8 bytes are accepted without trimming, composing or truncating', () => {
    for (const prefix of ['a', 'ế', 'e\u0301', '😀']) {
      const value = prefix.repeat(10);
      const boundary = value + 'x'.repeat(72 - Buffer.byteLength(value));
      assert.equal(newPasswordLengthError(boundary.slice(0, -1)), '');
      assert.equal(newPasswordLengthError(boundary), '');
      assert.match(newPasswordLengthError(boundary + ' '), /72 byte/);
    }
  });
});

describe('resetEmail', () => {
  test('reset email rejects empty, malformed, duplicate separators and invalid domain labels', () => {
    for (const email of ['', ' ', null, undefined, 'not-an-email', 'owner@', '@example.com', 'owner@example', 'owner@@example.com', 'owner name@example.com', 'owner@example..com', 'owner@-example.com', 'owner@example/com']) {
      assert.ok(getResetEmailError(email), String(email));
    }
  });

  test('reset email accepts normalized addresses and subdomains without changing the input', () => {
    for (const email of ['owner@example.com', ' OWNER@EXAMPLE.COM ', 'owner+reset@mail.example.com']) {
      assert.equal(getResetEmailError(email), '');
    }
  });

  test('reset email respects the API length limit', () => {
    assert.match(getResetEmailError('a'.repeat(250) + '@example.com'), /256/);
  });
});

describe('googleClientId', () => {
  test('trims configured client ID and returns null when omitted or blank', () => {
    assert.equal(
      resolveGoogleClientId('  123456.apps.googleusercontent.com  '),
      '123456.apps.googleusercontent.com'
    );
    for (const empty of [undefined, null, '', '   ', 123]) {
      assert.equal(resolveGoogleClientId(empty), null);
    }
  });

  test('classifies 409 Google conflict responses into link, register, or null', () => {
    assert.equal(
      getGoogleAuthConflictAction({ status: 409, message: `${ACCOUNT_LINK_REQUIRED_CODE}: need password` }),
      'link'
    );
    assert.equal(
      getGoogleAuthConflictAction({ status: 409, errors: [`${GOOGLE_REGISTRATION_REQUIRED_CODE}: choose role`] }),
      'register'
    );
    assert.equal(
      getGoogleAuthConflictAction({ status: 409, message: 'Some other conflict' }),
      null
    );
    assert.equal(
      getGoogleAuthConflictAction({ status: 400, message: GOOGLE_REGISTRATION_REQUIRED_CODE }),
      null
    );
  });

  test('builds Google OIDC id_token redirect URL with state and nonce', () => {
    const url = new URL(
      buildGoogleAuthUrl({
        clientId: 'client-123.apps.googleusercontent.com',
        redirectUri: 'http://localhost:5173/auth/google/callback',
        state: 'state-abc',
        nonce: 'nonce-xyz',
      })
    );
    assert.equal(url.origin + url.pathname, 'https://accounts.google.com/o/oauth2/v2/auth');
    assert.equal(url.searchParams.get('client_id'), 'client-123.apps.googleusercontent.com');
    assert.equal(url.searchParams.get('redirect_uri'), 'http://localhost:5173/auth/google/callback');
    assert.equal(url.searchParams.get('response_type'), 'id_token');
    assert.equal(url.searchParams.get('scope'), 'openid email profile');
    assert.equal(url.searchParams.get('state'), 'state-abc');
    assert.equal(url.searchParams.get('nonce'), 'nonce-xyz');
    assert.equal(url.searchParams.get('prompt'), 'select_account');
  });

  test('validates Google callback hash: accepts matching state/nonce, rejects mismatch/expiry and handles cancel', () => {
    const makeJwt = (payload) => {
      const encode = (obj) =>
        Buffer.from(JSON.stringify(obj), 'utf8').toString('base64url');
      return `${encode({ alg: 'RS256' })}.${encode(payload)}.sig`;
    };
    const now = 1_700_000_000_000;
    const savedState = {
      state: 'st-1',
      nonce: 'nn-1',
      mode: 'register',
      role: 'Tutor',
      rememberMe: false,
      returnUrl: '/tutors/123',
      createdAt: now - 10_000,
    };

    const validToken = makeJwt({ sub: 'sub-1', nonce: 'nn-1' });
    const parsed = parseGoogleCallbackParams({ hash: `#state=st-1&id_token=${validToken}` });
    assert.equal(parsed.state, 'st-1');
    assert.equal(parsed.idToken, validToken);

    const ok = validateGoogleCallback({ hash: `#state=st-1&id_token=${validToken}` }, savedState, now);
    assert.equal(ok.ok, true);
    assert.equal(ok.idToken, validToken);
    assert.deepEqual(ok.savedState, {
      mode: 'register',
      role: 'Tutor',
      rememberMe: false,
      returnUrl: '/tutors/123',
    });

    const badState = validateGoogleCallback({ hash: `#state=wrong&id_token=${validToken}` }, savedState, now);
    assert.equal(badState.ok, false);
    assert.equal(badState.cancelled, false);

    const badNonceToken = makeJwt({ sub: 'sub-1', nonce: 'wrong-nonce' });
    const badNonce = validateGoogleCallback({ hash: `#state=st-1&id_token=${badNonceToken}` }, savedState, now);
    assert.equal(badNonce.ok, false);

    const expired = validateGoogleCallback(
      { hash: `#state=st-1&id_token=${validToken}` },
      { ...savedState, createdAt: now - 20 * 60 * 1000 },
      now
    );
    assert.equal(expired.ok, false);

    const cancelled = validateGoogleCallback({ hash: '#error=access_denied&state=st-1' }, savedState, now);
    assert.equal(cancelled.ok, false);
    assert.equal(cancelled.cancelled, true);
    assert.equal(cancelled.mode, 'register');
  });
});
