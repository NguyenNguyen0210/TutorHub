import test, { afterEach } from 'node:test';
import assert from 'node:assert/strict';
import { setTimeout as sleep } from 'node:timers/promises';
import axios from 'axios';

// Minimal storage/window polyfills before importing authStore & api
function createStorage() {
  const map = new Map();
  return {
    getItem: (k) => (map.has(k) ? map.get(k) : null),
    setItem: (k, v) => map.set(k, String(v)),
    removeItem: (k) => map.delete(k),
    clear: () => map.clear(),
  };
}

if (!globalThis.localStorage) globalThis.localStorage = createStorage();
if (!globalThis.sessionStorage) globalThis.sessionStorage = createStorage();
if (!globalThis.window) {
  const target = new globalThis.EventTarget();
  globalThis.window = {
    addEventListener: target.addEventListener.bind(target),
    removeEventListener: target.removeEventListener.bind(target),
    dispatchEvent: target.dispatchEvent.bind(target),
    setTimeout: globalThis.setTimeout,
    clearTimeout: globalThis.clearTimeout,
  };
}
if (!globalThis.CustomEvent) {
  globalThis.CustomEvent = class CustomEvent extends globalThis.Event {
    constructor(type, init = {}) {
      super(type);
      this.detail = init.detail;
    }
  };
}

const { api, generateCorrelationId } = await import('../src/shared/api/api.js');
const { useAuthStore } = await import('../src/features/auth/store/authStore.js');
const { USER_KEY, TOKEN_KEY, REFRESH_KEY } = await import('../src/features/auth/store/authPersistence.js');
const { REQUEST_FEEDBACK_EVENT } = await import('../src/shared/utils/requestFeedback.js');

const originalApiAdapter = api.defaults.adapter;
const originalAxiosAdapter = axios.defaults.adapter;

afterEach(() => {
  api.defaults.adapter = originalApiAdapter;
  axios.defaults.adapter = originalAxiosAdapter;
});

function setAdapters({ onRefresh, onApi }) {
  axios.defaults.adapter = onRefresh;
  api.defaults.adapter = onApi;
}

function resetSession(user = { id: 'user-1', role: 'Student', fullName: 'User 1' }, accessToken = 'old-access', refreshToken = 'refresh-1') {
  globalThis.localStorage.clear();
  globalThis.sessionStorage.clear();
  useAuthStore.getState().login(user, { accessToken, refreshToken }, true);
}

function makeResponse(config, status, data) {
  return { status, statusText: String(status), headers: {}, config, data };
}

function makeAxiosError(config, status, data, code) {
  const err = new Error(`Request failed with status ${status || code}`);
  err.config = config;
  err.code = code;
  if (status) {
    err.response = makeResponse(config, status, data);
  }
  return err;
}

test('generateCorrelationId uses crypto.randomUUID format', () => {
  const id = generateCorrelationId();
  assert.match(id, /^corr-[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
});

test('5 concurrent 401s share one /auth/refresh call and all 5 replay with the new token', async () => {
  resetSession();
  let refreshCalls = 0;
  let resourceCalls = 0;

  setAdapters({
    onRefresh: async (config) => {
      refreshCalls++;
      await sleep(15);
      return makeResponse(config, 200, {
        success: true,
        data: { accessToken: 'new-access', refreshToken: 'refresh-2' },
      });
    },
    onApi: async (config) => {
      resourceCalls++;
      if (config.headers.Authorization === 'Bearer old-access') {
        throw makeAxiosError(config, 401, { message: 'Expired' });
      }
      assert.equal(config.headers.Authorization, 'Bearer new-access');
      return makeResponse(config, 200, { success: true, data: { ok: true } });
    },
  });

  const results = await Promise.all([
    api.get('/items/1'),
    api.get('/items/2'),
    api.get('/items/3'),
    api.get('/items/4'),
    api.get('/items/5'),
  ]);

  assert.equal(refreshCalls, 1);
  assert.equal(resourceCalls, 10);
  assert.equal(results.length, 5);
  assert.equal(useAuthStore.getState().accessToken, 'new-access');
});

test('follower request receiving 401 after replay does not trigger a second refresh', async () => {
  resetSession();
  let refreshCalls = 0;

  setAdapters({
    onRefresh: async (config) => {
      refreshCalls++;
      return makeResponse(config, 200, {
        success: true,
        data: { accessToken: 'new-access', refreshToken: 'refresh-2' },
      });
    },
    onApi: async (config) => {
      throw makeAxiosError(config, 401, { message: 'Still unauthorized' });
    },
  });

  await assert.rejects(() => api.get('/protected', { errorPresentation: 'local' }), (err) => err.status === 401);
  assert.equal(refreshCalls, 1);
});

test('late 401 after token already rotated replays once without calling /auth/refresh again', async () => {
  resetSession();
  let refreshCalls = 0;
  let releaseLateRequest;
  const lateGate = new Promise((resolve) => { releaseLateRequest = resolve; });

  setAdapters({
    onRefresh: async (config) => {
      refreshCalls++;
      return makeResponse(config, 200, {
        success: true,
        data: { accessToken: 'new-access', refreshToken: 'refresh-2' },
      });
    },
    onApi: async (config) => {
      if (config.url === '/slow' && config.headers.Authorization === 'Bearer old-access') {
        await lateGate;
        throw makeAxiosError(config, 401, { message: 'Late 401' });
      }
      if (config.headers.Authorization === 'Bearer old-access') {
        throw makeAxiosError(config, 401, { message: 'Expired' });
      }
      return makeResponse(config, 200, { success: true, data: { ok: config.url } });
    },
  });

  const slowPromise = api.get('/slow');
  const fastResult = await api.get('/fast');
  assert.deepEqual(fastResult, { ok: '/fast' });
  assert.equal(refreshCalls, 1);

  releaseLateRequest();
  const slowResult = await slowPromise;
  assert.deepEqual(slowResult, { ok: '/slow' });
  assert.equal(refreshCalls, 1);
});

test('replay failure (409) emits exactly one request-feedback error event', async () => {
  resetSession();
  const errorEvents = [];
  const listener = (e) => {
    if (e.detail?.status === 'error') errorEvents.push(e.detail);
  };
  globalThis.window.addEventListener(REQUEST_FEEDBACK_EVENT, listener);

  try {
    setAdapters({
      onRefresh: async (config) => makeResponse(config, 200, {
        success: true,
        data: { accessToken: 'new-access', refreshToken: 'refresh-2' },
      }),
      onApi: async (config) => {
        if (config.headers.Authorization === 'Bearer old-access') {
          throw makeAxiosError(config, 401, { message: 'Expired' });
        }
        throw makeAxiosError(config, 409, { message: 'Conflict after replay' });
      },
    });

    await assert.rejects(() => api.post('/bookings', { serviceId: 's1' }), (err) => err.status === 409);
    assert.equal(errorEvents.length, 1);
  } finally {
    globalThis.window.removeEventListener(REQUEST_FEEDBACK_EVENT, listener);
  }
});

test('refresh network timeout or 5xx does not logout, while 401 on refresh logs out', async () => {
  resetSession();
  setAdapters({
    onRefresh: async (config) => { throw makeAxiosError(config, 0, null, 'ECONNABORTED'); },
    onApi: async (config) => { throw makeAxiosError(config, 401, { message: 'Expired' }); },
  });

  await assert.rejects(() => api.get('/profile', { errorPresentation: 'local' }));
  assert.equal(useAuthStore.getState().isAuthenticated, true);
  assert.equal(useAuthStore.getState().user?.id, 'user-1');

  setAdapters({
    onRefresh: async (config) => { throw makeAxiosError(config, 401, { message: 'Refresh revoked' }); },
    onApi: async (config) => { throw makeAxiosError(config, 401, { message: 'Expired' }); },
  });

  await assert.rejects(() => api.get('/profile', { errorPresentation: 'local' }));
  assert.equal(useAuthStore.getState().isAuthenticated, false);
});

test('session switch during in-flight 401 does not refresh or replay under new account', async () => {
  resetSession({ id: 'user-A', role: 'Student', fullName: 'A' }, 'token-A', 'refresh-A');
  let refreshCalls = 0;
  let releaseA;
  let enteredA;
  const gateA = new Promise((resolve) => { releaseA = resolve; });
  const enteredPromise = new Promise((resolve) => { enteredA = resolve; });

  setAdapters({
    onRefresh: async (config) => {
      refreshCalls++;
      return makeResponse(config, 200, { success: true, data: { accessToken: 'new-A' } });
    },
    onApi: async (config) => {
      enteredA();
      await gateA;
      throw makeAxiosError(config, 401, { message: 'Expired A' });
    },
  });

  const promiseA = api.get('/student/wallet', { errorPresentation: 'local' });
  await enteredPromise;
  // Switch to User B while A is in-flight before A's 401 arrives
  useAuthStore.getState().login({ id: 'user-B', role: 'Tutor', fullName: 'B' }, { accessToken: 'token-B', refreshToken: 'refresh-B' }, true);
  releaseA();

  await assert.rejects(() => promiseA, (err) => err.status === 401);
  assert.equal(refreshCalls, 0);
  assert.equal(useAuthStore.getState().user?.id, 'user-B');
  assert.equal(useAuthStore.getState().accessToken, 'token-B');
});

test('logout offline uses errorPresentation local so no global error feedback is emitted', async () => {
  resetSession();
  const globalErrors = [];
  const listener = (e) => {
    if (e.detail?.status === 'error' && e.detail?.errorPresentation !== 'local') {
      globalErrors.push(e.detail);
    }
  };
  globalThis.window.addEventListener(REQUEST_FEEDBACK_EVENT, listener);

  try {
    api.defaults.adapter = async (config) => {
      throw makeAxiosError(config, 0, null, 'ERR_NETWORK');
    };
    await useAuthStore.getState().logout();
    assert.equal(useAuthStore.getState().isAuthenticated, false);
    assert.equal(globalErrors.length, 0);
  } finally {
    globalThis.window.removeEventListener(REQUEST_FEEDBACK_EVENT, listener);
  }
});

function dispatchStorageEvent(key, storageArea = globalThis.localStorage) {
  const event = new globalThis.Event('storage');
  event.key = key;
  event.storageArea = storageArea;
  globalThis.window.dispatchEvent(event);
}

test('cross-tab storage event syncs rotated tokens, preserves user identity, and replays 401 without refreshing', async () => {
  resetSession({ id: 'user-1', role: 'Student', fullName: 'User 1' }, 'old-access', 'refresh-1');
  const originalUserRef = useAuthStore.getState().user;
  let refreshCalls = 0;
  let releaseInFlight;
  let entered;
  const gate = new Promise((resolve) => { releaseInFlight = resolve; });
  const enteredPromise = new Promise((resolve) => { entered = resolve; });

  setAdapters({
    onRefresh: async (config) => {
      refreshCalls++;
      return makeResponse(config, 200, { success: true, data: { accessToken: 'unexpected', refreshToken: 'unexpected' } });
    },
    onApi: async (config) => {
      if (config.headers.Authorization === 'Bearer old-access') {
        entered();
        await gate;
        throw makeAxiosError(config, 401, { message: 'Expired' });
      }
      assert.equal(config.headers.Authorization, 'Bearer tab1-access');
      return makeResponse(config, 200, { success: true, data: { synced: true } });
    },
  });

  const inFlight = api.get('/student/wallet');
  await enteredPromise;

  // Simulate Tab 1 rotating tokens into localStorage while Tab 2's request is in flight.
  globalThis.localStorage.setItem(REFRESH_KEY, 'tab1-refresh');
  dispatchStorageEvent(REFRESH_KEY);
  globalThis.localStorage.setItem(TOKEN_KEY, 'tab1-access');
  dispatchStorageEvent(TOKEN_KEY);

  assert.equal(useAuthStore.getState().accessToken, 'tab1-access');
  assert.equal(useAuthStore.getState().refreshToken, 'tab1-refresh');
  assert.equal(useAuthStore.getState().user, originalUserRef);

  releaseInFlight();
  const result = await inFlight;
  assert.deepEqual(result, { synced: true });
  assert.equal(refreshCalls, 0);
});

test('cross-tab storage event logs out on auth removal and ignores unrelated keys or sessionStorage-only tabs', () => {
  resetSession({ id: 'user-1', role: 'Student', fullName: 'User 1' }, 'acc-1', 'ref-1');

  // Unrelated key does not disturb auth state.
  globalThis.localStorage.setItem('tutorhub_theme', 'dark');
  dispatchStorageEvent('tutorhub_theme');
  assert.equal(useAuthStore.getState().isAuthenticated, true);

  // Another tab logs out (clears auth keys from localStorage).
  globalThis.localStorage.removeItem(USER_KEY);
  globalThis.localStorage.removeItem(TOKEN_KEY);
  globalThis.localStorage.removeItem(REFRESH_KEY);
  dispatchStorageEvent(USER_KEY);
  assert.equal(useAuthStore.getState().isAuthenticated, false);
  assert.equal(useAuthStore.getState().user, null);
  assert.equal(useAuthStore.getState().accessToken, null);
  assert.equal(useAuthStore.getState().refreshToken, null);

  // A tab logged in with rememberMe=false (sessionStorage) is not overwritten by localStorage events.
  useAuthStore.getState().login(
    { id: 'session-user', role: 'Tutor', fullName: 'Session Tutor' },
    { accessToken: 'session-acc', refreshToken: 'session-ref' },
    false
  );
  globalThis.localStorage.setItem(USER_KEY, JSON.stringify({ id: 'other', role: 'Student' }));
  globalThis.localStorage.setItem(TOKEN_KEY, 'other-acc');
  globalThis.localStorage.setItem(REFRESH_KEY, 'other-ref');
  dispatchStorageEvent(TOKEN_KEY);

  assert.equal(useAuthStore.getState().user?.id, 'session-user');
  assert.equal(useAuthStore.getState().accessToken, 'session-acc');
  assert.equal(useAuthStore.getState().rememberMe, false);
});
