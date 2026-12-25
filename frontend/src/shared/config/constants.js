/**
 * Domain Constants for TutorHub Platform
 */

export const API_BASE_URL = import.meta.env?.VITE_API_BASE_URL || 'http://localhost:5129/api/v1';

/**
 * Resolve a SignalR hub URL from an explicit override or by deriving the origin/prefix from API_BASE_URL.
 */
export function resolveHubUrl(hubPath, explicitUrl = null, apiBaseUrl = API_BASE_URL) {
  const override = typeof explicitUrl === 'string' ? explicitUrl.trim() : '';
  if (override) return override;

  const normalizedPath = hubPath.startsWith('/') ? hubPath : `/${hubPath}`;
  const base = String(apiBaseUrl || '').trim().replace(/\/+$/, '');
  if (!base) return normalizedPath;

  try {
    const parsed = new URL(base);
    const prefix = parsed.pathname.replace(/\/+$/, '').replace(/\/api(?:\/v\d+)?$/i, '');
    return `${parsed.origin}${prefix}${normalizedPath}`;
  } catch {
    const prefix = base.replace(/\/api(?:\/v\d+)?$/i, '');
    return `${prefix}${normalizedPath}`;
  }
}

export const REALTIME_HUB_URL = resolveHubUrl('/hubs/realtime', import.meta.env?.VITE_REALTIME_HUB_URL);

export function resolveGoogleClientId(rawValue) {
  if (typeof rawValue !== 'string') return null;
  const trimmed = rawValue.trim();
  return trimmed || null;
}

export const GOOGLE_CLIENT_ID = resolveGoogleClientId(import.meta.env?.VITE_GOOGLE_CLIENT_ID);
