export function isWishlistItemPending(pendingMutations, itemType, itemId) {
  if (!itemType || !itemId || !Array.isArray(pendingMutations)) return false;
  return pendingMutations.some((v) => v?.itemType === itemType && v?.itemId === itemId);
}
