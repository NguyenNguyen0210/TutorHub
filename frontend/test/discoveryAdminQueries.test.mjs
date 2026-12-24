import test from 'node:test';
import assert from 'node:assert/strict';
import axios from 'axios';
import { QueryClient } from '@tanstack/react-query';
import { api, ApiError } from '../src/shared/api/api.js';
import { tutorService } from '../src/features/tutors/api/tutor.service.js';
import {
  DISCOVERY_REQUEST_TIMEOUT_MS,
  discoveryKeys,
  keepPreviousPageOnly,
  sameDiscoveryCriteria,
} from '../src/features/discovery/utils/marketplaceQueries.js';
import {
  adminQueryKeys,
  invalidateAdminStats,
  invalidateAfterRefundSettlement,
} from '../src/features/admin/utils/adminQueries.js';

test('keepPreviousPageOnly retains data only when pageNumber changes and drops it on keyword or filter changes', () => {
  const baseFilters = {
    categoryId: null,
    subjectId: null,
    search: 'toan',
    minPrice: null,
    maxPrice: null,
    minRating: null,
    sortBy: null,
    pageNumber: 1,
    pageSize: 12,
  };
  const pageOne = { items: [{ id: '1' }], totalCount: 24 };
  const prevQuery = { queryKey: discoveryKeys.tutors(baseFilters) };

  assert.equal(sameDiscoveryCriteria(baseFilters, { ...baseFilters, pageNumber: 2 }), true);
  assert.equal(keepPreviousPageOnly(pageOne, prevQuery, { ...baseFilters, pageNumber: 2 }), pageOne);

  for (const changed of [
    { ...baseFilters, search: 'anh', pageNumber: 1 },
    { ...baseFilters, categoryId: 'cat-1', pageNumber: 1 },
    { ...baseFilters, sortBy: 'rating_desc', pageNumber: 1 },
    { ...baseFilters, minRating: 4.8, pageNumber: 1 },
  ]) {
    assert.equal(sameDiscoveryCriteria(baseFilters, changed), false);
    assert.equal(keepPreviousPageOnly(pageOne, prevQuery, changed), undefined);
  }
});

test('tutorService discovery GETs use 10s timeout, forward signal, and keep Vietnamese message and traceId on timeout', async t => {
  const controller = new globalThis.AbortController();
  const captured = [];
  const originalAdapter = api.defaults.adapter;
  t.after(() => { api.defaults.adapter = originalAdapter; });

  api.defaults.adapter = async config => {
    captured.push(config);
    throw new axios.AxiosError('timeout of 10000ms exceeded', 'ECONNABORTED', config);
  };

  for (const invoke of [
    () => tutorService.getTutors({ search: 'toan', pageNumber: 1 }, { signal: controller.signal }),
    () => tutorService.getPublicServices({ search: 'ielts', pageNumber: 1 }, { signal: controller.signal }),
  ]) {
    await assert.rejects(invoke, err => {
      assert.ok(err instanceof ApiError);
      assert.equal(err.kind, 'timeout');
      assert.match(err.message, /10 giây/);
      assert.match(err.traceId, /^corr-[0-9a-f-]{36}$/i);
      return true;
    });
  }

  assert.equal(captured.length, 2);
  for (const config of captured) {
    assert.equal(config.timeout, DISCOVERY_REQUEST_TIMEOUT_MS);
    assert.equal(config.signal, controller.signal);
    assert.match(config.headers['X-Correlation-ID'], /^corr-[0-9a-f-]{36}$/i);
  }
});

test('tutorService catalog reads forward AbortSignal and subjects params', async t => {
  const controller = new globalThis.AbortController();
  const calls = [];
  t.mock.method(api, 'get', async (path, options) => {
    calls.push({ path, options });
    return [];
  });

  await tutorService.getCategories({ signal: controller.signal });
  await tutorService.getSubjects({ pageSize: 50 }, { signal: controller.signal });

  assert.equal(calls[0].path, '/categories');
  assert.equal(calls[0].options.signal, controller.signal);
  assert.equal(calls[1].path, '/subjects');
  assert.deepEqual(calls[1].options.params, { pageSize: 50 });
  assert.equal(calls[1].options.signal, controller.signal);
});

test('admin stats and refund settlement invalidation refreshes all periods for the acting admin only', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: 60000 } } });
  const adminAAll = adminQueryKeys.stats('admin-a', 'All');
  const adminA7d = adminQueryKeys.stats('admin-a', 'SevenDays');
  const adminBAll = adminQueryKeys.stats('admin-b', 'All');
  const txList = ['admin-transactions', 'admin-a', {}, 1];
  const revenue = ['admin-revenue-overview', 'admin-a'];
  const deadDashboard = ['admin-dashboard'];

  for (const key of [adminAAll, adminA7d, adminBAll, txList, revenue, deadDashboard]) {
    client.setQueryData(key, { ok: true });
  }

  await invalidateAdminStats(client, 'admin-a');
  assert.equal(client.getQueryState(adminAAll).isInvalidated, true);
  assert.equal(client.getQueryState(adminA7d).isInvalidated, true);
  assert.equal(client.getQueryState(adminBAll).isInvalidated, false);

  client.setQueryData(adminAAll, { ok: 2 });
  await invalidateAfterRefundSettlement(client, 'admin-a');
  assert.equal(client.getQueryState(adminAAll).isInvalidated, true);
  assert.equal(client.getQueryState(txList).isInvalidated, true);
  assert.equal(client.getQueryState(revenue).isInvalidated, true);
  assert.equal(client.getQueryState(adminBAll).isInvalidated, false);
  assert.equal(client.getQueryState(deadDashboard).isInvalidated, false);
});
