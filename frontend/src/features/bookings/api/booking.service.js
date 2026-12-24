/**
 * Booking Service — /api/v1/bookings
 *
 * Contract (BookingsController + BookingDto):
 * - GET  /bookings                → PagedResult<BookingSummaryDto>
 * - POST /bookings                body { serviceId: Guid } → 201 BookingDto
 * - GET  /bookings/{id}           → BookingDto
 * - POST /bookings/{id}/cancel    body { reason } → BookingDto
 */
import { api } from '../../../shared/api/api.js';
import { idempotencyHeaders } from '../../../shared/api/idempotency.js';

export const bookingService = {
  /**
   * GET /bookings → PagedResult<BookingSummaryDto>
   * Params: { status, fromDate, toDate, pageNumber, pageSize }
   */
  async getMyBookings({ status = null, fromDate = null, toDate = null, pageNumber = 1, pageSize = 10, signal } = {}) {
    const params = { pageNumber, pageSize };
    if (status) params.status = status;
    if (fromDate) params.fromDate = fromDate;
    if (toDate) params.toDate = toDate;
    const res = await api.get('/bookings', signal ? { params, signal } : { params });
    return res;
  },

  /** POST /bookings → BookingDto (tạo hold 15 phút) */
  async createBooking(serviceId, idempotencyKey = null) {
    const headers = idempotencyHeaders(idempotencyKey);
    const res = await api.post('/bookings', { serviceId }, { headers });
    return res;
  },

  /** GET /bookings/{id} → BookingDto */
  async getBookingById(id, { signal } = {}) {
    const res = await api.get(`/bookings/${id}`, { signal });
    return res;
  },

  /** POST /bookings/{id}/cancel → BookingDto */
  async cancelBooking(id, reason = 'Người dùng hủy đặt chỗ') {
    const res = await api.post(`/bookings/${id}/cancel`, { reason });
    return res;
  },
};

export default bookingService;
