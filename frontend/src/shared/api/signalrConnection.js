import { HubConnectionBuilder, LogLevel, HttpTransportType } from '@microsoft/signalr';
import { refreshSessionToken } from './api.js';
import { useAuthStore } from '../../features/auth/store/authStore.js';

export function isTokenCurrent(token, bufferMs = 30_000) {
  try {
    const payload = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const { exp } = JSON.parse(atob(payload));
    return typeof exp === 'number' && exp * 1000 > Date.now() + bufferMs;
  } catch {
    return false;
  }
}

export function createHubAccessTokenFactory() {
  // A connection belongs to the account that created it, including on reconnect.
  const getUserId = (state) => state?.user?.id ?? state?.user?.userId ?? null;
  const userId = getUserId(useAuthStore.getState());
  const session = () => {
    const state = useAuthStore.getState();
    if (!userId || getUserId(state) !== userId || !state.isAuthenticated || !state.accessToken) {
      throw new Error('SignalR session is no longer active.');
    }
    return state;
  };
  return async () => {
    if (!isTokenCurrent(session().accessToken)) {
      // Use the shared refresh promise directly so REST and hubs share one rotation.
      await refreshSessionToken();
    }
    return session().accessToken;
  };
}

export function createAuthenticatedHubConnection(hubUrl) {
  return new HubConnectionBuilder()
    .withUrl(hubUrl, {
      accessTokenFactory: createHubAccessTokenFactory(),
      transport: HttpTransportType.WebSockets | HttpTransportType.LongPolling,
    })
    .withAutomaticReconnect([0, 2000, 5000, 10000])
    .configureLogging(LogLevel.Warning)
    .build();
}

function waitForRetry(delay, signal) {
  return new Promise(resolve => {
    const finish = () => {
      clearTimeout(timer);
      signal?.removeEventListener('abort', finish);
      resolve();
    };
    const timer = setTimeout(finish, delay);
    signal?.addEventListener('abort', finish, { once: true });
    if (signal?.aborted) finish();
  });
}

// SignalR automatic reconnect only applies after a successful initial start.
export async function startHubConnection(connection, signal, retryDelays = [2000, 5000, 10000]) {
  for (let attempt = 0; !signal?.aborted; attempt++) {
    try {
      await connection.start();
      return { retried: attempt > 0 };
    } catch (error) {
      if (signal?.aborted) return { retried: attempt > 0, aborted: true };
      if (attempt >= retryDelays.length) throw error;
      await waitForRetry(retryDelays[attempt], signal);
    }
  }
  return { retried: false, aborted: true };
}
