import { useCallback, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../auth/store/authStore.js';
import { useFinancialRequest } from '../../../shared/hooks/useIdempotencyKey.js';
import bookingService from '../api/booking.service.js';
import { invalidateAfterBookingCreated } from '../utils/bookingQueries.js';

const selectUserId = state => state.user?.id ?? state.user?.userId ?? null;

export function useCreateBooking() {
  const queryClient = useQueryClient();
  const runFinancial = useFinancialRequest();
  const inFlightRef = useRef(false);
  const [pendingServiceId, setPendingServiceId] = useState(null);

  const createBooking = useCallback(async (serviceId) => {
    if (!serviceId || inFlightRef.current) return null;
    const ownerId = selectUserId(useAuthStore.getState());
    inFlightRef.current = true;
    setPendingServiceId(serviceId);
    try {
      const booking = await runFinancial(
        `reserve:${serviceId}`,
        { serviceId },
        key => bookingService.createBooking(serviceId, key),
        '/bookings',
      );
      if (booking?.id && ownerId && selectUserId(useAuthStore.getState()) === ownerId) {
        await invalidateAfterBookingCreated(queryClient, ownerId, booking.id);
      }
      return booking;
    } finally {
      inFlightRef.current = false;
      setPendingServiceId(null);
    }
  }, [queryClient, runFinancial]);

  return {
    createBooking,
    isPending: pendingServiceId !== null,
    pendingServiceId,
  };
}
