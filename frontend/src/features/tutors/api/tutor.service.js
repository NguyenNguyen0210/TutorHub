/**
 * Tutor Service — Khám phá gia sư, danh mục, gói học và quản lý dịch vụ.
 *
 * Contract:
 * - GET /categories                 → CategoryDto[]
 * - GET /subjects                   → SubjectDto[]
 * - GET /tutors                     → PagedResult<TutorSummaryDto>
 * - GET /tutors/{id}                → TutorProfileDto
 * - GET /tutors/{id}/services       → ServiceSummaryDto[]
 * - GET /tutors/{id}/reviews        → PagedResult<TutorPublicReviewDto>
 * - GET /tutors/me/services         → ServiceDto[]
 * - POST /tutors/me/application     → TutorApplicationDto
 * - GET /tutors/me/application      → TutorApplicationDto
 */
import { api, generateCorrelationId } from '../../../shared/api/api.js';

function toNumber(value, fallback = 0) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function toNullableNumber(value) {
  if (value === null || value === undefined || value === '') return null;
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : null;
}

function normalizeSubjectNames(subjects) {
  if (!Array.isArray(subjects)) return [];
  return subjects
    .map((subject) => {
      if (typeof subject === 'string') return subject;
      return subject?.subjectName ?? subject?.name ?? null;
    })
    .filter(Boolean);
}

export function normalizeTutorSummary(raw = {}) {
  return {
    id: raw.id,
    userId: raw.userId ?? null,
    fullName: raw.fullName || '',
    avatarUrl: raw.avatarUrl || null,
    bio: raw.bio || '',
    education: raw.education || '',
    experienceYears: toNumber(raw.experienceYears, 0),
    ratingAvg: toNumber(raw.ratingAvg ?? raw.rating, 0),
    totalReviews: toNumber(raw.totalReviews, 0),
    subjects: normalizeSubjectNames(raw.subjects),
    minPrice: toNullableNumber(raw.minPrice),
    isVerified: Boolean(raw.isVerified),
    university: raw.university || null,
    major: raw.major || null,
    degreeLevel: raw.degreeLevel || null,
    certifications: raw.certifications || null,
    achievements: raw.achievements || null,
  };
}

export function normalizeServiceSummary(raw = {}) {
  return {
    id: raw.id,
    title: raw.title || '',
    subjectName: raw.subjectName || '',
    totalSessions: toNumber(raw.totalSessions, 0),
    sessionDurationMinutes: toNumber(raw.sessionDurationMinutes, 0),
    price: toNullableNumber(raw.price),
    hasTrialLesson: Boolean(raw.hasTrialLesson),
    learningScope: raw.learningScope || null,
    expectedOutcome: raw.expectedOutcome || null,
  };
}

export function normalizeTutorProfile(raw = {}) {
  return {
    ...normalizeTutorSummary(raw),
    experiences: Array.isArray(raw.experiences) ? raw.experiences : [],
    credentials: Array.isArray(raw.credentials) ? raw.credentials : [],
    ratingDistribution: raw.ratingDistribution || [0, 0, 0, 0, 0],
    latitude: toNullableNumber(raw.latitude),
    longitude: toNullableNumber(raw.longitude),
    subjects: Array.isArray(raw.subjects)
      ? raw.subjects.map((subject) => ({
          id: subject?.id ?? null,
          subjectId: subject?.subjectId ?? null,
          subjectName: subject?.subjectName ?? subject?.name ?? '',
        }))
      : [],
    services: Array.isArray(raw.services) ? raw.services.map(normalizeServiceSummary) : [],
    reviews: Array.isArray(raw.reviews) ? raw.reviews.map(normalizeTutorReview) : [],
  };
}

export function normalizeTutorReview(raw = {}) {
  const comment = raw.comment || '';
  const tutorReply = raw.tutorReply || null;

  return {
    id: raw.id,
    enrollmentId: raw.enrollmentId ?? null,
    studentName: raw.studentName || 'Học viên ẩn danh',
    studentAvatarUrl: raw.studentAvatarUrl || null,
    rating: toNumber(raw.rating, 0),
    comment,
    // Backend TutorPublicReviewDto có trả 2 field này; thiếu khai báo ở đây
    // khiến phần "phản hồi từ gia sư" không bao giờ hiển thị.
    tutorReply,
    tutorRepliedAt: raw.tutorRepliedAt ?? null,
    createdAt: raw.createdAt ?? null,
  };
}

export function normalizePublicServiceItem(raw = {}) {
  return {
    id: raw.id,
    title: raw.title || '',
    description: raw.description || '',
    shortDescription: raw.shortDescription || null,
    learningScope: raw.learningScope || null,
    expectedOutcome: raw.expectedOutcome || null,
    subjectId: raw.subjectId || null,
    subjectName: raw.subjectName || '',
    categoryId: raw.categoryId || null,
    categoryName: raw.categoryName || '',
    totalSessions: toNumber(raw.totalSessions, 1),
    sessionDurationMinutes: toNumber(raw.sessionDurationMinutes, 60),
    price: toNumber(raw.price, 0),
    hasTrialLesson: Boolean(raw.hasTrialLesson || raw.trialVideoUrl || raw.trialLessonUrl),
    trialLessonUrl: raw.trialLessonUrl || null,
    trialVideoUrl: raw.trialVideoUrl || null,
    tutorProfileId: raw.tutorProfileId || null,
    tutorUserId: raw.tutorUserId || null,
    tutorName: raw.tutorName || '',
    tutorAvatarUrl: raw.tutorAvatarUrl || null,
    tutorRating: toNumber(raw.tutorRating, 0),
    tutorTotalReviews: toNumber(raw.tutorTotalReviews, 0),
    totalStudents: toNumber(raw.totalStudents, 0),
    createdAt: raw.createdAt || null,
  };
}

function normalizePaged(raw, normalizeItem) {
  const source = Array.isArray(raw?.items) ? raw.items : [];
  const items = source.map(normalizeItem);
  return {
    items,
    totalCount: toNumber(raw?.totalCount, items.length),
    pageNumber: toNumber(raw?.pageNumber, 1),
    pageSize: toNumber(raw?.pageSize, items.length),
    totalPages: toNumber(raw?.totalPages, items.length > 0 ? 1 : 0),
    hasPreviousPage: Boolean(raw?.hasPreviousPage),
    hasNextPage: Boolean(raw?.hasNextPage),
  };
}

export const tutorService = {
  /** GET /categories → CategoryDto[] */
  async getCategories({ signal } = {}) {
    const res = await api.get('/categories', signal ? { signal } : undefined);
    return Array.isArray(res) ? res : [];
  },

  /** GET /subjects → SubjectDto[] */
  async getSubjects(params = {}, options = {}) {
    const res = await api.get('/subjects', options.signal ? { params, signal: options.signal } : { params });
    if (Array.isArray(res)) return res;
    if (Array.isArray(res?.items)) return res.items;
    return [];
  },

  /**
   * GET /tutors → PagedResult<TutorSummaryDto>
   */
  async getTutors(filters = {}, options = {}) {
    const {
      categoryId = null,
      subjectId = null,
      minPrice = null,
      maxPrice = null,
      minRating = null,
      degreeLevel = null,
      university = null,
      certification = null,
      minExperience = null,
      maxExperience = null,
      search = '',
      sortBy = null,
      pageNumber = 1,
      pageSize = 12,
    } = filters;

    const params = { pageNumber, pageSize };
    if (categoryId) params.categoryId = categoryId;
    if (subjectId) params.subjectId = subjectId;
    if (minPrice != null) params.minPrice = minPrice;
    if (maxPrice != null) params.maxPrice = maxPrice;
    if (minRating != null) params.minRating = minRating;
    if (degreeLevel && degreeLevel !== 'All') params.degreeLevel = degreeLevel;
    if (university && university !== 'All') params.university = university;
    if (certification && certification !== 'All') params.certification = certification;
    if (minExperience != null) params.minExperience = minExperience;
    if (maxExperience != null) params.maxExperience = maxExperience;
    if (search && search.trim()) params.search = search.trim();
    if (sortBy) params.sortBy = sortBy;

    const correlationId = generateCorrelationId();
    try {
      const res = await api.get('/tutors', {
        params,
        signal: options.signal,
        timeout: options.timeout ?? 10000,
        headers: { 'X-Correlation-ID': correlationId },
      });
      return normalizePaged(res, normalizeTutorSummary);
    } catch (err) {
      if (err && !err.traceId && err.kind === 'timeout') {
        err.traceId = correlationId;
      }
      throw err;
    }
  },

  /**
   * GET /services → PagedResult<PublicServiceListItemDto>
   */
  async getPublicServices(filters = {}, options = {}) {
    const {
      categoryId = null,
      subjectId = null,
      minPrice = null,
      maxPrice = null,
      minRating = null,
      search = '',
      sortBy = null,
      pageNumber = 1,
      pageSize = 12,
    } = filters;

    const params = { pageNumber, pageSize };
    if (categoryId) params.categoryId = categoryId;
    if (subjectId) params.subjectId = subjectId;
    if (minPrice != null) params.minPrice = minPrice;
    if (maxPrice != null) params.maxPrice = maxPrice;
    if (minRating != null) params.minRating = minRating;
    if (search && search.trim()) params.search = search.trim();
    if (sortBy) params.sortBy = sortBy;

    const correlationId = generateCorrelationId();
    try {
      const res = await api.get('/services', {
        params,
        signal: options.signal,
        timeout: options.timeout ?? 10000,
        headers: { 'X-Correlation-ID': correlationId },
      });
      return normalizePaged(res, normalizePublicServiceItem);
    } catch (err) {
      if (err && !err.traceId && err.kind === 'timeout') {
        err.traceId = correlationId;
      }
      throw err;
    }
  },

  /**
   * GET /services/{id} → ServiceDetailDto
   */
  async getServiceById(id, { signal } = {}) {
    const res = await api.get(`/services/${id}`, { signal });
    return res;
  },

  /** GET /tutors/{id} → TutorProfileDto */
  async getTutorById(id, { signal } = {}) {
    const res = await api.get(`/tutors/${id}`, signal ? { signal } : undefined);
    return normalizeTutorProfile(res);
  },

  /** GET /tutors/{id}/busy-slots → TutorBusySlotDto[] */
  async getTutorBusySlots(id, params = {}, { signal } = {}) {
    const res = await api.get(`/tutors/${id}/busy-slots`, signal ? { params, signal } : { params });
    return Array.isArray(res) ? res : [];
  },

  /** GET /tutors/me/services → ServiceDto[] (Tutor workspace) */
  async getMyServices({ signal } = {}) {
    const res = await api.get('/tutors/me/services', signal ? { signal } : undefined);
    if (Array.isArray(res)) return res;
    if (Array.isArray(res?.items)) return res.items;
    return [];
  },

  /** Private details include drafts and paused packages, with owner authorization. */
  async getMyServiceById(serviceId, { signal } = {}) {
    return api.get(`/tutors/me/services/${serviceId}`, signal ? { signal } : undefined);
  },

  /** POST /tutors/me/services → ServiceDto */
  async createService(data) {
    const res = await api.post('/tutors/me/services', data);
    return res;
  },

  /** PATCH /tutors/me/services/{serviceId} → ServiceDto */
  async updateService(serviceId, data) {
    const res = await api.patch(`/tutors/me/services/${serviceId}`, data, { errorPresentation: 'local' });
    return res;
  },

  /** POST /tutors/me/services/{serviceId}/publish → ServiceDto */
  async publishService(serviceId) {
    const res = await api.post(`/tutors/me/services/${serviceId}/publish`);
    return res;
  },

  /** POST /tutors/me/services/{serviceId}/unpublish → ServiceDto */
  async unpublishService(serviceId) {
    const res = await api.post(`/tutors/me/services/${serviceId}/unpublish`);
    return res;
  },

  /** POST /tutors/me/services/{serviceId}/pause → ServiceDto */
  async pauseService(serviceId) {
    const res = await api.post(`/tutors/me/services/${serviceId}/pause`);
    return res;
  },

  /** POST /tutors/me/services/{serviceId}/resume → ServiceDto */
  async resumeService(serviceId) {
    const res = await api.post(`/tutors/me/services/${serviceId}/resume`);
    return res;
  },

  /** POST /tutors/me/application → TutorApplicationDto */
  async submitTutorApplication(payload) {
    return api.post('/tutors/me/application', payload);
  },

  /** GET /tutors/me/application → TutorApplicationDto */
  async getMyTutorApplication({ signal } = {}) {
    return api.get('/tutors/me/application', signal ? { signal } : undefined);
  },

  /**
   * GET /tutors/{id}/reviews → PagedResult<TutorPublicReviewDto>
   */
  async getTutorReviews(id, pageNumber = 1, pageSize = 10, { signal } = {}) {
    const params = { pageNumber, pageSize };
    const res = await api.get(`/tutors/${id}/reviews`, signal ? { params, signal } : { params });
    return normalizePaged(res, normalizeTutorReview);
  },

  /** POST /tutors/me/application/resubmit → TutorApplicationDto */
  async resubmitTutorApplication(payload) {
    return api.post('/tutors/me/application/resubmit', payload);
  },

  /** PUT /tutors/me/subjects body { subjects: [{ subjectId, isActive }] } → TutorSubjectDto[] */
  async updateMySubjects(subjects) {
    const payload = Array.isArray(subjects) ? { subjects } : subjects;
    return api.put('/tutors/me/subjects', payload, { errorPresentation: 'local' });
  },

  /** POST /reviews/{reviewId}/reply body { reply } → ReviewDto */
  async replyReview(reviewId, reply) {
    return api.post(`/reviews/${reviewId}/reply`, { reply }, { errorPresentation: 'local' });
  },
};

export default tutorService;
