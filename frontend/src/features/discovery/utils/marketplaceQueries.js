export const DISCOVERY_REQUEST_TIMEOUT_MS = 10000;

export const discoveryKeys = {
  categories: () => ['discovery', 'categories'],
  subjects: (params = { pageSize: 50 }) => ['discovery', 'subjects', params],
  tutors: filters => ['marketplace', 'tutors', filters],
  services: filters => ['marketplace', 'services', filters],
};

export function sameDiscoveryCriteria(a, b) {
  if (!a || !b) return false;
  const keys = new Set([...Object.keys(a), ...Object.keys(b)]);
  for (const key of keys) {
    if (key === 'pageNumber') continue;
    if (a[key] !== b[key]) return false;
  }
  return true;
}

export function keepPreviousPageOnly(previousData, previousQuery, nextFilters) {
  const prevFilters = previousQuery?.queryKey?.[2];
  if (!previousData || !prevFilters) return undefined;
  return sameDiscoveryCriteria(prevFilters, nextFilters) ? previousData : undefined;
}
