/**
 * Enrollment Service — /api/v1/enrollments
 *
 * Contract (EnrollmentsController):
 * - GET  /enrollments        → PagedResult<EnrollmentSummaryDto>
 * - GET  /enrollments/{id}   → EnrollmentDetailDto (kèm `sessions`)
 * - POST /enrollments/{id}/cancel body { reason } → EnrollmentDto
 * - POST /enrollments/{id}/tutor-cannot-continue body { reason } → EnrollmentDto
 */
import { api } from '../../../shared/api/api.js';

function toNumber(value, fallback = 0) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function normalizePaged(raw) {
  const items = Array.isArray(raw?.items) ? raw.items : [];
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

export const enrollmentService = {
  /**
   * GET /enrollments → PagedResult<EnrollmentSummaryDto>
   */
  async getMyEnrollments({ status = null, pageNumber = 1, pageSize = 10, signal } = {}) {
    const params = { pageNumber, pageSize };
    if (status) params.status = status;
    const res = await api.get('/enrollments', signal ? { params, signal } : { params });
    return normalizePaged(res);
  },
  async getAllMyEnrollments({ signal } = {}) {
    const items = [];
    let pageNumber = 1;
    let page;
    do {
      page = await enrollmentService.getMyEnrollments({ pageNumber, pageSize: 100, signal });
      items.push(...page.items);
      pageNumber += 1;
    } while (page.hasNextPage);
    return { items: [...new Map(items.map(item => [item.id, item])).values()] };
  },

  /** GET /enrollments/{id} → EnrollmentDetailDto (kèm danh sách `sessions`) */
  async getEnrollmentById(id, { signal } = {}) {
    const res = await api.get(`/enrollments/${id}`, signal ? { signal } : undefined);
    return res;
  },

  // A session can still render its summary during a temporary detail outage.
  async getEnrollmentForDisplay(id, { allowSummaryOnly = false, signal } = {}) {
    let detail;
    try {
      detail = await enrollmentService.getEnrollmentById(id, { signal });
      if (!detail) return null;
    } catch (error) {
      if (signal?.aborted || error?.code === 'ERR_CANCELED') throw error;
      const temporary = error.status === 0 || error.status >= 500;
      if (!allowSummaryOnly || !temporary) throw error;
    }
    const fields = ['studentName', 'studentAvatarUrl', 'tutorName', 'tutorAvatarUrl', 'releasedAmount', 'refundedAmount'];
    if (detail && fields.every(field => Object.hasOwn(detail, field))) return detail;

    // Compatibility with the earlier API, where only the list supplied these fields.
    const summaries = await enrollmentService.getAllMyEnrollments({ signal }).catch(() => null);
    const summary = summaries?.items.find(item => item.id === id);
    return detail ? { ...summary, ...detail } : summary ?? null;
  },

  /** POST /enrollments/{id}/cancel body { reason } → EnrollmentDto */
  async cancelEnrollment(id, reason = 'Học viên yêu cầu dừng khóa học') {
    const res = await api.post(`/enrollments/${id}/cancel`, { reason });
    return res;
  },

  /** POST /enrollments/{id}/tutor-cannot-continue body { reason } → EnrollmentDto */
  async tutorCannotContinue(id, reason = 'Gia sư không thể tiếp tục giảng dạy') {
    const res = await api.post(`/enrollments/${id}/tutor-cannot-continue`, { reason });
    return res;
  },

  /** POST /enrollments/{id}/reviews body { rating, comment } → ReviewDto */
  async createReview(id, rating, comment) {
    const res = await api.post(`/enrollments/${id}/reviews`, { rating, comment });
    return res;
  },

  /** GET /enrollments/{id}/reviews → ReviewDto */
  async getReview(id, { signal } = {}) {
    const res = await api.get(`/enrollments/${id}/reviews`, signal ? { signal } : undefined);
    return res;
  },
};

export default enrollmentService;
