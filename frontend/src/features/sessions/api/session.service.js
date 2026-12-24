/**
 * Session Service — /api/v1/sessions
 *
 * Contract (SessionsController):
 * - GET  /sessions                    → List<SessionCalendarDto>
 * - GET  /sessions/{id}               → SessionDto
 * - POST /sessions/{id}/schedule      body { startAt, endAt } → SessionDto
 * - GET  /sessions/{id}/learning-record → LearningRecordDto
 * - POST /sessions/{id}/learning-record body { content } → LearningRecordDto
 */
import { api } from '../../../shared/api/api.js';
import { validateBatchSize } from '../utils/scheduling.js';

export const sessionService = {
  /**
   * GET /sessions → SessionCalendarDto[]
   */
  async getMySessions(params = {}, { signal } = {}) {
    const res = await api.get('/sessions', signal ? { params, signal } : { params });
    if (Array.isArray(res)) return res;
    if (Array.isArray(res?.items)) return res.items;
    return [];
  },

  /** GET /sessions/{id} → SessionDto */
  async getSessionById(id, { signal } = {}) {
    const res = await api.get(`/sessions/${id}`, signal ? { signal } : undefined);
    return res;
  },

  /** POST /sessions/{id}/schedule body { startAt, endAt } → SessionDto */
  async scheduleSession(id, startAt, endAt) {
    const res = await api.post(`/sessions/${id}/schedule`, { startAt, endAt }, { errorPresentation: 'local' });
    return res;
  },

  /** POST /sessions/schedule-batch body { items: [{ sessionId, startAt, endAt }] } → SessionDto[] */
  async scheduleSessionsBatch(items) {
    validateBatchSize(items);
    const res = await api.post('/sessions/schedule-batch', { items }, { errorPresentation: 'local' });
    return Array.isArray(res) ? res : [];
  },

  /** GET /sessions/{id}/learning-record → LearningRecordDto */
  async getLearningRecord(id, { signal } = {}) {
    const res = await api.get(`/sessions/${id}/learning-record`, signal ? { signal } : undefined);
    return res;
  },

  /** POST /sessions/{id}/learning-record body { content } → LearningRecordDto */
  async createLearningRecord(id, content) {
    const res = await api.post(`/sessions/${id}/learning-record`, { content }, { errorPresentation: 'local' });
    return res;
  },

  /** POST /sessions/{id}/cancel body { reason } → SessionDto */
  async cancelSession(id, reason) {
    const res = await api.post(`/sessions/${id}/cancel`, { reason });
    return res;
  },
};

export default sessionService;
