import axios from 'axios';
import { api } from './api.js';
import { API_BASE_URL } from '../config/constants.js';

// Demo videos are up to 100 MB, so the default 15s request timeout would abort
// a normal upload on a mobile connection.
const DEMO_VIDEO_UPLOAD_TIMEOUT_MS = 10 * 60 * 1000;

export function createMediaService({ apiClient = api, putDirect = axios.put, apiBaseUrl = API_BASE_URL, origin = null } = {}) {
  const buildMediaUrl = (path) => {
    const resolvedOrigin = origin || (typeof window !== 'undefined' ? window.location?.origin : null) || 'http://localhost';
    return new URL(`${apiBaseUrl.replace(/\/$/, '')}${path}`, resolvedOrigin).href;
  };

  return {
    async uploadServiceCover(file) {
      const body = new FormData();
      body.append('file', file);
      body.append('mediaType', 'ServiceCover');
      const media = await apiClient.post('/media/upload', body, { headers: { 'Content-Type': 'multipart/form-data' }, errorPresentation: 'local' });
      if (!media?.id) throw new Error('Chưa thể tải ảnh bìa.');
      return buildMediaUrl(`/media/${media.id}/cover`);
    },

    /**
     * Direct-to-object-storage 3-step upload for MP4 demo videos (<= 100 MB):
     * 1) POST /media/presigned-upload-url -> staging PUT URL
     * 2) PUT directly to object storage (raw axios without TutorHub auth headers)
     * 3) POST /media/complete-upload -> backend validates signature & promotes object
     */
    async uploadServiceDemoVideo(file, onProgress) {
      if (!file) throw new Error('Chưa chọn tệp video demo.');

      const contentType = 'video/mp4';
      const presigned = await apiClient.post(
        '/media/presigned-upload-url',
        {
          fileName: file.name,
          contentType,
          estimatedSize: file.size,
          mediaType: 'ServiceDemoVideo',
        },
        { errorPresentation: 'local' },
      );

      if (!presigned?.uploadUrl || !presigned?.objectKey) {
        throw new Error('Không thể khởi tạo phiên tải video demo.');
      }

      await putDirect(presigned.uploadUrl, file, {
        headers: { 'Content-Type': contentType },
        timeout: DEMO_VIDEO_UPLOAD_TIMEOUT_MS,
        onUploadProgress: (event) => {
          if (typeof onProgress !== 'function') return;
          const total = event.total || file?.size || 0;
          onProgress(total ? Math.min(100, Math.round((event.loaded * 100) / total)) : 0);
        },
      });

      const media = await apiClient.post(
        '/media/complete-upload',
        {
          objectKey: presigned.objectKey,
          originalFileName: file.name,
          contentType,
          fileSize: file.size,
          mediaType: 'ServiceDemoVideo',
        },
        { errorPresentation: 'local' },
      );

      if (!media?.id) throw new Error('Chưa thể hoàn tất tải video demo.');
      return buildMediaUrl(`/media/${media.id}/demo-video`);
    },

    async uploadAvatar(file) {
      const body = new FormData();
      body.append('file', file);
      body.append('mediaType', 'Avatar');
      const media = await apiClient.post('/media/upload', body, { headers: { 'Content-Type': 'multipart/form-data' }, errorPresentation: 'local' });
      if (!media?.id) throw new Error('Chưa thể tải ảnh đại diện.');
      return buildMediaUrl(`/media/${media.id}/avatar`);
    },

    async uploadCertificate(file) {
      const body = new FormData();
      body.append('file', file);
      body.append('mediaType', 'Certificate');
      return apiClient.post('/media/upload', body, { headers: { 'Content-Type': 'multipart/form-data' }, errorPresentation: 'local' });
    },
  };
}

export const mediaService = createMediaService();
