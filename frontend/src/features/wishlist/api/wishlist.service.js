import api from '../../../shared/api/api.js';

export const wishlistService = {
  async getWishlistIds() {
    return await api.get('/wishlist/ids') || { tutorIds: [], serviceIds: [] };
  },

  async getWishlistItems(type, page = 1, pageSize = 10) {
    return await api.get('/wishlist', {
      params: { type, page, pageSize },
    }) || { items: [], totalCount: 0, page, pageSize };
  },

  async addWishlistItem(itemType, itemId) {
    return api.put(`/wishlist/${encodeURIComponent(itemType)}/${encodeURIComponent(itemId)}`);
  },

  async removeWishlistItem(itemType, itemId) {
    return api.delete(`/wishlist/${encodeURIComponent(itemType)}/${encodeURIComponent(itemId)}`);
  },
};

export default wishlistService;
