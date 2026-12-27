import test from 'node:test';
import assert from 'node:assert/strict';

const storage = () => ({ getItem: () => null, setItem() {}, removeItem() {} });
globalThis.localStorage = storage();
globalThis.sessionStorage = storage();
globalThis.window = { dispatchEvent() {} };

const { createMediaService } = await import('../src/shared/api/media.service.js');

test('uploadServiceDemoVideo uses 3-step direct presigned PUT flow and reports progress', async () => {
  const apiCalls = [];
  const putCalls = [];
  const progressEvents = [];

  const mockApi = {
    async post(url, body, config) {
      apiCalls.push({ url, body, config });
      if (url === '/media/presigned-upload-url') {
        return {
          uploadUrl: 'https://storage.example/staging/demo.mp4?X-Amz-Signature=abc',
          objectKey: 'staging/demo-videos/00000000-0000-0000-0000-000000000001/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.mp4',
          expiresInMinutes: 15,
        };
      }
      if (url === '/media/complete-upload') {
        return { id: '3f2504e0-4f89-41d3-9a0c-0305e82c3301' };
      }
      throw new Error(`Unexpected API call: ${url}`);
    },
  };

  const mockPut = async (url, file, config) => {
    putCalls.push({ url, file, config });
    config.onUploadProgress({ loaded: 500, total: 1000 });
    config.onUploadProgress({ loaded: 1000, total: 1000 });
  };

  const svc = createMediaService({
    apiClient: mockApi,
    putDirect: mockPut,
    apiBaseUrl: '/api/v1',
    origin: 'https://tutorhub.vn',
  });

  const fakeFile = { name: 'lesson-demo.mp4', size: 1000, type: 'video/mp4' };
  const playbackUrl = await svc.uploadServiceDemoVideo(fakeFile, (pct) => progressEvents.push(pct));

  assert.equal(playbackUrl, 'https://tutorhub.vn/api/v1/media/3f2504e0-4f89-41d3-9a0c-0305e82c3301/demo-video');
  assert.deepEqual(apiCalls.map((c) => c.url), ['/media/presigned-upload-url', '/media/complete-upload']);
  assert.equal(apiCalls[0].body.mediaType, 'ServiceDemoVideo');
  assert.equal(apiCalls[0].body.estimatedSize, 1000);
  assert.equal(putCalls.length, 1);
  assert.equal(putCalls[0].config.headers['Content-Type'], 'video/mp4');
  assert.equal(apiCalls[1].body.objectKey, 'staging/demo-videos/00000000-0000-0000-0000-000000000001/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.mp4');
  assert.deepEqual(progressEvents, [50, 100]);
});
