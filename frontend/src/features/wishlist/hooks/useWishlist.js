import { createElement } from 'react';
import { useQuery, useMutation, useMutationState, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { wishlistService } from '../api/wishlist.service.js';
import { useAuthStore } from '../../auth/store/authStore';
import { useToast } from '../../../shared/components/ui/Toast';
import WishlistUndoAction from '@/features/discovery/components/WishlistUndoAction';

// Per-item monotonic sequence prevents an older Undo toast from overwriting a newer user action.
let nextActionSeq = 0;
const latestSequenceByItem = new Map();

function itemKey(userId, itemType, itemId) {
  return `${userId ?? ''}:${itemType}:${String(itemId ?? '').toLowerCase()}`;
}

export function claimWishlistActionSequence(userId, itemType, itemId) {
  const seq = ++nextActionSeq;
  latestSequenceByItem.set(itemKey(userId, itemType, itemId), seq);
  return seq;
}

export function isLatestWishlistAction(userId, itemType, itemId, sequence) {
  return latestSequenceByItem.get(itemKey(userId, itemType, itemId)) === sequence;
}

import { isWishlistItemPending } from '../utils/wishlistPending.js';

export { isWishlistItemPending };

export function useWishlist() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const { isAuthenticated, user } = useAuthStore();
  const toast = useToast();
  const idsQueryKey = ['wishlist', 'ids', user?.id];
  const mutationKey = ['wishlist', 'mutate', user?.id];

  const { data: wishlistIds = { tutorIds: [], serviceIds: [] } } = useQuery({
    queryKey: idsQueryKey,
    queryFn: wishlistService.getWishlistIds,
    enabled: Boolean(isAuthenticated),
    staleTime: 5 * 60 * 1000,
  });

  // TanStack Query v5 UI-based optimistic state: pending mutation variables override server IDs
  // until invalidation settles, with automatic revert on error (no manual snapshots or rollback).
  const pendingMutations = useMutationState({
    filters: { mutationKey, status: 'pending' },
    select: (mutation) => mutation.state.variables,
  });

  const isPending = pendingMutations.length > 0;
  const isItemPending = (itemType, itemId) => isWishlistItemPending(pendingMutations, itemType, itemId);

  const isFavorited = (itemType, itemId) => {
    if (!isAuthenticated || !itemId) return false;
    const strId = String(itemId).toLowerCase();

    for (let i = pendingMutations.length - 1; i >= 0; i--) {
      const pending = pendingMutations[i];
      if (pending?.itemType === itemType && String(pending.itemId).toLowerCase() === strId) {
        return Boolean(pending.nextSaved);
      }
    }

    const list = itemType === 'Tutor' ? wishlistIds.tutorIds : itemType === 'Service' ? wishlistIds.serviceIds : [];
    return (list || []).some((id) => String(id).toLowerCase() === strId);
  };

  const mutation = useMutation({
    mutationKey,
    mutationFn: ({ itemType, itemId, nextSaved }) =>
      nextSaved
        ? wishlistService.addWishlistItem(itemType, itemId)
        : wishlistService.removeWishlistItem(itemType, itemId),
    onError: (err) => {
      const message =
        err?.response?.data?.message || err?.message || 'Có lỗi xảy ra khi cập nhật danh sách yêu thích.';
      if (typeof toast?.error === 'function') {
        toast.error(message);
      } else if (typeof toast?.showToast === 'function') {
        toast.showToast({ title: 'Thao tác không thành công', message, type: 'error' });
      }
    },
    onSuccess: (_data, { itemType, itemId, nextSaved, sequence, userId }) => {
      if (useAuthStore.getState().user?.id !== userId) return;
      if (!isLatestWishlistAction(userId, itemType, itemId, sequence)) return;

      let notificationId;
      notificationId = toast.success(createElement(WishlistUndoAction, {
        itemType,
        itemId,
        saved: nextSaved,
        userId,
        actionSequence: sequence,
        dismiss: () => toast.dismiss(notificationId),
      }), 10000);
    },
    onSettled: (_data, _error, { userId }) => Promise.all([
      queryClient.invalidateQueries({ queryKey: ['wishlist', 'items', userId] }),
      queryClient.invalidateQueries({ queryKey: ['wishlist', 'ids', userId] }),
    ]),
  });

  const toggle = (itemType, itemId) => {
    if (!itemId || isItemPending(itemType, itemId)) return;
    if (!isAuthenticated) {
      const message = 'Vui lòng đăng nhập để lưu vào danh sách yêu thích.';
      if (typeof toast?.info === 'function') {
        toast.info(message);
      } else if (typeof toast?.showToast === 'function') {
        toast.showToast({ title: 'Yêu cầu đăng nhập', message, type: 'info' });
      }
      const returnUrl = typeof window !== 'undefined'
        ? window.location.pathname + window.location.search + window.location.hash
        : '/';
      navigate('/auth/login', { state: { returnUrl } });
      return;
    }

    const nextSaved = !isFavorited(itemType, itemId);
    const sequence = claimWishlistActionSequence(user?.id, itemType, itemId);
    mutation.mutate({ itemType, itemId, nextSaved, sequence, userId: user?.id });
  };

  return {
    wishlistIds,
    isFavorited,
    toggle,
    isPending,
    isItemPending,
  };
}

export default useWishlist;
