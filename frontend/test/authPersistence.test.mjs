import test from 'node:test';
import assert from 'node:assert/strict';
import { getSavedRememberMe, persistLogin } from '../src/features/auth/store/authPersistence.js';

function storage() {
  const values = new Map();
  return {
    getItem: (key) => values.get(key) ?? null,
    setItem: (key, value) => values.set(key, String(value)),
    removeItem: (key) => values.delete(key),
  };
}

for (const rememberMe of [true, false]) {
  test(`refresh persists tokens in the original storage when rememberMe=${rememberMe}`, () => {
    globalThis.localStorage = storage();
    globalThis.sessionStorage = storage();
    const user = { id: 'student', role: 'Student' };

    persistLogin(user, { accessToken: 'first', refreshToken: 'refresh-1' }, rememberMe);
    assert.equal(getSavedRememberMe(), rememberMe);

    persistLogin(user, { accessToken: 'second', refreshToken: 'refresh-2' }, getSavedRememberMe());
    const selected = rememberMe ? globalThis.localStorage : globalThis.sessionStorage;
    const other = rememberMe ? globalThis.sessionStorage : globalThis.localStorage;
    assert.equal(selected.getItem('tutorhub_token'), 'second');
    assert.equal(selected.getItem('tutorhub_refresh_token'), 'refresh-2');
    assert.equal(other.getItem('tutorhub_token'), null);
    assert.equal(other.getItem('tutorhub_refresh_token'), null);
  });
}

for (const rememberMe of [true, false]) {
  test(`loginWithExternal respects rememberMe=${rememberMe} storage selection`, async () => {
    globalThis.localStorage = storage();
    globalThis.sessionStorage = storage();
    const { useAuthStore } = await import('../src/features/auth/store/authStore.js');

    await useAuthStore.getState().loginWithExternal(
      {
        accessToken: 'google-access',
        refreshToken: 'google-refresh',
        user: {
          id: 'user-1',
          email: 'google@example.com',
          fullName: 'Google User',
          role: 'Student',
          idProfile: 'sp-1',
        },
      },
      rememberMe
    );

    const selected = rememberMe ? globalThis.localStorage : globalThis.sessionStorage;
    const other = rememberMe ? globalThis.sessionStorage : globalThis.localStorage;
    assert.equal(useAuthStore.getState().rememberMe, rememberMe);
    assert.equal(getSavedRememberMe(), rememberMe);
    assert.equal(selected.getItem('tutorhub_token'), 'google-access');
    assert.equal(selected.getItem('tutorhub_refresh_token'), 'google-refresh');
    assert.equal(other.getItem('tutorhub_token'), null);
    assert.equal(other.getItem('tutorhub_refresh_token'), null);
  });
}
