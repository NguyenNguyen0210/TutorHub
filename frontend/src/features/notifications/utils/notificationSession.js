export function shouldClearQueryCacheOnUserChange(prevUserId, nextUserId) {
  return Boolean(prevUserId && prevUserId !== nextUserId);
}
