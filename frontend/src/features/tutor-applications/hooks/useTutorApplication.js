import { useQuery } from '@tanstack/react-query';
import tutorService from '@/features/tutors/api/tutor.service';

export const tutorApplicationKey = userId => ['tutor-application', userId];

/** Share the confirmed status between the account menu, route guard, and application page. */
export function useTutorApplication(userId, enabled) {
  return useQuery({
    queryKey: tutorApplicationKey(userId),
    queryFn: ({ signal }) => tutorService.getMyTutorApplication({ signal }),
    enabled: Boolean(userId && enabled),
    staleTime: 60000,
    retry: false,
    refetchOnWindowFocus: true,
  });
}
