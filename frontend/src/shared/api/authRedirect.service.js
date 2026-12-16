import enrollmentService from '../../features/enrollments/api/enrollment.service';
import tutorService from '../../features/tutors/api/tutor.service';
import { resolveAuthRedirect } from '../utils/authRedirect';

export function getPostAuthDestination(role, returnUrl) {
  return resolveAuthRedirect(role, returnUrl, {
    getEnrollments: (params) => enrollmentService.getMyEnrollments(params),
    getTutorApplication: () => tutorService.getMyTutorApplication(),
  });
}
