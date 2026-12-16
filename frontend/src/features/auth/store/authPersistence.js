export const USER_KEY = 'tutorhub_user';
export const TOKEN_KEY = 'tutorhub_token';
export const REFRESH_KEY = 'tutorhub_refresh_token';
export const AUTH_STORAGE_KEYS = [USER_KEY, TOKEN_KEY, REFRESH_KEY];

function defaultStorages() {
  return {
    local: typeof localStorage !== 'undefined' ? localStorage : null,
    session: typeof sessionStorage !== 'undefined' ? sessionStorage : null,
  };
}

function safeGet(storage, key) {
  try {
    return storage?.getItem(key) ?? null;
  } catch {
    return null;
  }
}

function safeSet(storage, key, value) {
  try {
    storage?.setItem(key, value);
  } catch {
    // Ignore storage quota or private-mode restrictions.
  }
}

function safeRemove(storage, key) {
  try {
    storage?.removeItem(key);
  } catch {
    // Ignore restricted storage errors.
  }
}

export const getStoredItem = (key, storages = defaultStorages()) =>
  safeGet(storages.local, key) || safeGet(storages.session, key);

export const getSavedRememberMe = (storages = defaultStorages()) =>
  safeGet(storages.local, REFRESH_KEY) !== null;

export function clearAuthStorage(storages = defaultStorages()) {
  for (const key of AUTH_STORAGE_KEYS) {
    safeRemove(storages.local, key);
    safeRemove(storages.session, key);
  }
}

export function loadPersistedAuth(storages = defaultStorages()) {
  const rawUser = getStoredItem(USER_KEY, storages);
  const accessToken = getStoredItem(TOKEN_KEY, storages) || null;
  const refreshToken = getStoredItem(REFRESH_KEY, storages) || null;
  const rememberMe = getSavedRememberMe(storages);

  if (!rawUser) {
    return { user: null, accessToken, refreshToken, rememberMe };
  }

  try {
    const parsed = JSON.parse(rawUser);
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed) || typeof parsed.role !== 'string') {
      clearAuthStorage(storages);
      return { user: null, accessToken: null, refreshToken: null, rememberMe: false };
    }
    return { user: parsed, accessToken, refreshToken, rememberMe };
  } catch {
    clearAuthStorage(storages);
    return { user: null, accessToken: null, refreshToken: null, rememberMe: false };
  }
}

export function updatePersistedUser(updatedUser, storages = defaultStorages()) {
  const serialized = JSON.stringify(updatedUser);
  if (safeGet(storages.local, USER_KEY) !== null) {
    safeSet(storages.local, USER_KEY, serialized);
  }
  if (safeGet(storages.session, USER_KEY) !== null) {
    safeSet(storages.session, USER_KEY, serialized);
  }
}

export function persistLogin(userData, tokens, rememberMe, storages = defaultStorages()) {
  const targetStorage = rememberMe ? storages.local : storages.session;
  const alternateStorage = rememberMe ? storages.session : storages.local;

  for (const key of AUTH_STORAGE_KEYS) {
    safeRemove(alternateStorage, key);
  }

  safeSet(targetStorage, USER_KEY, JSON.stringify(userData));
  safeSet(targetStorage, TOKEN_KEY, tokens.accessToken);
  if (tokens.refreshToken) {
    safeSet(targetStorage, REFRESH_KEY, tokens.refreshToken);
  }
}
