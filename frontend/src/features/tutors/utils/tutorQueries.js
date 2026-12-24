export const TUTOR_REVIEWS_PAGE_SIZE = 10;

export const tutorKeys = {
  profile: tutorId => ['tutor', tutorId],
  reviewsAll: tutorId => ['tutor', tutorId, 'reviews'],
  reviews: (tutorId, pageSize = TUTOR_REVIEWS_PAGE_SIZE) => ['tutor', tutorId, 'reviews', pageSize],
  busySlots: (tutorId, from, to) => ['tutor', tutorId, 'busy-slots', from, to],
  myServices: userId => ['tutor-my-services', userId],
  myServiceDetail: (userId, serviceId) => ['tutor-my-service', userId, serviceId],
};

export function invalidateTutorReviewModeration(queryClient, tutorId) {
  if (!tutorId) return Promise.resolve();
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: tutorKeys.reviewsAll(tutorId) }),
    queryClient.invalidateQueries({ queryKey: tutorKeys.profile(tutorId) }),
  ]);
}
