import { useQuery } from '@tanstack/react-query';
import sessionService from '../api/session.service.js';

export const sessionKeys = {
  list: userId => ['my-sessions', userId],
  detail: (userId, sessionId) => ['session-detail', userId, sessionId],
  learningRecord: (userId, sessionId) => ['session-learning-record', userId, sessionId],
  enrollmentSummary: (userId, enrollmentId) => ['session-enrollment-summary', userId, enrollmentId],
};

export function useMySessions(userId, options = {}) {
  const { enabled = true, ...rest } = options;
  return useQuery({
    queryKey: sessionKeys.list(userId),
    queryFn: ({ signal }) => sessionService.getMySessions({}, { signal }),
    enabled: Boolean(userId && enabled),
    ...rest,
  });
}

export function useSessionDetail(userId, sessionId, options = {}) {
  const { enabled = true, ...rest } = options;
  return useQuery({
    queryKey: sessionKeys.detail(userId, sessionId),
    queryFn: ({ signal }) => sessionService.getSessionById(sessionId, { signal }),
    enabled: Boolean(userId && sessionId && enabled),
    retry: false,
    ...rest,
  });
}
