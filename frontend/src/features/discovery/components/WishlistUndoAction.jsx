import React from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { userFacingError } from '@/shared/utils/userFacingError';
import { wishlistService } from '@/features/wishlist/api/wishlist.service';
import { claimWishlistActionSequence, isLatestWishlistAction } from '@/features/wishlist/hooks/useWishlist';
import { useAuthStore } from '@/features/auth/store/authStore';
import { useToast } from '@/shared/components/ui/Toast';

export default function WishlistUndoAction({ itemType, itemId, userId, saved = false, actionSequence, dismiss }) {
  const queryClient = useQueryClient();
  const toast = useToast();
  const desiredSaved = !saved;

  const undoMutation = useMutation({
    mutationKey: ['wishlist', 'mutate', userId],
    mutationFn: () => (
      desiredSaved
        ? wishlistService.addWishlistItem(itemType, itemId)
        : wishlistService.removeWishlistItem(itemType, itemId)
    ),
    onSuccess: () => {
      dismiss();
      toast.success(`${desiredSaved ? 'Đã lưu lại' : 'Đã bỏ lưu'} ${itemType === 'Tutor' ? 'gia sư' : 'gói học'}.`);
    },
    onError: (err) => {
      toast.error(userFacingError(err, 'Không thể hoàn tác. Vui lòng thử lại.'));
    },
    onSettled: () => Promise.all([
      queryClient.invalidateQueries({ queryKey: ['wishlist', 'ids', userId] }),
      queryClient.invalidateQueries({ queryKey: ['wishlist', 'items', userId] }),
    ]),
  });

  const restore = () => {
    if (undoMutation.isPending) return;
    if (useAuthStore.getState().user?.id !== userId || !useAuthStore.getState().isAuthenticated) {
      toast.error('Vui lòng đăng nhập lại để cập nhật danh sách yêu thích.');
      dismiss();
      return;
    }
    // Never let an outdated Undo toast overwrite a newer save/unsave action on the same item.
    if (actionSequence != null && !isLatestWishlistAction(userId, itemType, itemId, actionSequence)) {
      dismiss();
      return;
    }
    claimWishlistActionSequence(userId, itemType, itemId);
    undoMutation.mutate({ itemType, itemId, nextSaved: desiredSaved });
  };

  return (
    <span className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1">
      <span>{`${saved ? 'Đã lưu' : 'Đã bỏ lưu'} ${itemType === 'Tutor' ? 'gia sư' : 'gói học'}.`}</span>
      <button
        type="button"
        onClick={restore}
        disabled={undoMutation.isPending}
        aria-busy={undoMutation.isPending || undefined}
        className="min-h-11 rounded px-1 font-semibold underline underline-offset-4 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-current disabled:opacity-60"
      >
        {undoMutation.isPending ? 'Đang hoàn tác…' : 'Hoàn tác'}
      </button>
    </span>
  );
}
