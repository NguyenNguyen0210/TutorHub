import { useQuery } from '@tanstack/react-query';
import enrollmentService from '../api/enrollment.service.js';

export const enrollmentKeys = {
  list: userId => ['my-enrollments', userId],
  detail: (userId, id) => ['enrollment-detail', userId, id],
  review: (userId, id) => ['enrollment-review', userId, id],
};

export function useMyEnrollments(userId, optionsOrEnabled = true) {
  const options = typeof optionsOrEnabled === 'boolean'
    ? { enabled: optionsOrEnabled }
    : (optionsOrEnabled || {});
  const { enabled = true, ...rest } = options;
  return useQuery({
    queryKey: enrollmentKeys.list(userId),
    queryFn: ({ signal }) => enrollmentService.getAllMyEnrollments({ signal }),
    enabled: Boolean(userId && enabled),
    ...rest,
  });
}
