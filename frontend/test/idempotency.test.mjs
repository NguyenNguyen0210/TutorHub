import test from 'node:test';
import assert from 'node:assert/strict';
import { idempotencyHeaders } from '../src/shared/api/idempotency.js';
import { createIdempotencyKeyStore } from '../src/shared/hooks/useIdempotencyKey.js';

test('financial request headers always contain a reusable idempotency key', () => {
  const generated = idempotencyHeaders()['Idempotency-Key'];
  assert.match(generated, /^[0-9a-f-]{36}$/i);
  assert.equal(idempotencyHeaders(generated)['Idempotency-Key'], generated);
});

test('createIdempotencyKeyStore reuses key on retry, rotates on payload change, and resets on completion', () => {
  let seq = 0;
  const store = createIdempotencyKeyStore(() => `key-${++seq}`);

  // Retry same payload -> identical key
  const k1 = store.getKey({ amount: 200000 });
  const k1Retry = store.getKey({ amount: 200000 });
  assert.equal(k1, 'key-1');
  assert.equal(k1Retry, 'key-1');

  // Changed payload -> new key
  const k2 = store.getKey({ amount: 300000 });
  assert.equal(k2, 'key-2');

  // Completed & reset -> fresh key even for identical payload
  store.reset();
  const k3 = store.getKey({ amount: 300000 });
  assert.equal(k3, 'key-3');
});

import { createFinancialRunner, historyAllowsRetry, requirePaymentRedirect, VNPAY_RETENTION_HOURS } from '../src/shared/api/financialRecovery.js';
import { userFacingError } from '../src/shared/utils/userFacingError.js';

function fixture(confirmRetry = () => true, retentionHours) {
  let user = 'a';
  const data = new Map();
  const storage = { getItem: k => data.get(k), setItem: (k, v) => data.set(k, v), removeItem: k => data.delete(k) };
  const runner = () => createFinancialRunner({ storage, currentUser: () => user, confirmRetry });
  const keys = [];
  const run = (result, check = async () => true, accountNumber = 'secret') => runner()('a', 'withdraw', { accountNumber }, async key => {
    keys.push(key);
    if (result instanceof Error) throw result;
    return result;
  }, check, retentionHours);
  return { run, keys, data, switchUser: () => { user = 'b'; } };
}

test('lost response, processing and completed replay share a key across remounts', async () => {
  const { run, keys, data } = fixture();
  await assert.rejects(run(new Error('offline')));
  assert.doesNotMatch([...data.values()].join(), /secret/);
  await assert.rejects(run(Object.assign(new Error(), { code: 'IDEMPOTENCY_PROCESSING', status: 409 })));
  assert.equal(await run('replayed'), 'replayed');
  assert.equal(new Set(keys).size, 1);
  assert.equal(data.size, 0);
});

test('failed attempt needs verified state and separate confirmation before another mutation', async () => {
  const { run, keys } = fixture();
  await assert.rejects(run(Object.assign(new Error(), { code: 'IDEMPOTENCY_FAILED', status: 409 })));
  await assert.rejects(run('unsafe', async () => false));
  await assert.rejects(run('unsafe', async () => { throw new Error('offline'); }));
  assert.equal(keys.length, 1);
  assert.equal(await run('verified'), 'verified');
  assert.notEqual(keys[0], keys[1]);
});

test('business conflict is preserved, does not itself trigger another mutation', async () => {
  const { run, keys } = fixture();
  const conflict = Object.assign(new Error('business'), { status: 409 });
  await assert.rejects(run(conflict), err => err === conflict);
  assert.equal(keys.length, 1);
  assert.equal(userFacingError(conflict, 'business'), 'business');
  await run('replay');
  assert.equal(keys[0], keys[1]);
});

test('account change suppresses stale result and simultaneous writes share a lock', async () => {
  const { run, switchUser, keys } = fixture();
  let resolve;
  const first = run(new Promise(done => { resolve = done; }));
  while (!keys.length) await new Promise(done => globalThis.setTimeout(done, 0));
  await assert.rejects(run('duplicate'), { code: 'IDEMPOTENCY_PROCESSING' });
  switchUser();
  resolve('old result');
  await assert.rejects(first, { code: 'SESSION_CHANGED' });
  assert.equal(keys.length, 1);
});

function page(items = [], totalCount = items.length) {
  return { items, pageNumber: 1, pageSize: 2, totalCount, totalPages: Math.ceil(totalCount / 2),
    hasPreviousPage: false, hasNextPage: totalCount > 2 };
}

test('history with a possible committed withdrawal never authorizes a new key', () => {
  const start = Date.now();
  assert.equal(historyAllowsRetry(page([{ amount: 100, requestedAt: '2024-02-29T12:00:00.1234567Z' }]), 200, start), true);
  const row = (amount, age) => ({ amount, requestedAt: new Date(start - age).toISOString() });
  assert.equal(historyAllowsRetry(page([row(200, 0)]), 200, start), false);
  assert.equal(historyAllowsRetry(page([row(200, 60000)]), 200, start), false);
  assert.equal(historyAllowsRetry(page([row(100, 0), row(100, 60000)], 3), 200, start), false);
  assert.equal(historyAllowsRetry(page([row(100, 0), row(200, 60001)], 3), 200, start), true);
  assert.equal(historyAllowsRetry(page(), 200, start), true);
  assert.equal(historyAllowsRetry(null, 200, start), false);
});

test('a failed key survives unverified wallet history without confirmation or another POST', async t => {
  const { default: api } = await import('../src/shared/api/api.js');
  const { studentWalletService } = await import('../src/features/student-wallets/api/studentWallet.service.js');
  const { walletService } = await import('../src/features/tutor-wallets/api/wallet.service.js');
  let raw;
  t.mock.method(api, 'get', async () => raw);
  const old = { amount: 100, requestedAt: '2020-01-01T00:00:00Z' };
  for (const load of [studentWalletService.getMyTopUpRequests, studentWalletService.getMyWithdrawals, walletService.getWithdrawals]) {
    let confirms = 0;
    const { run, keys, data } = fixture(() => { confirms++; return true; });
    const check = async start => historyAllowsRetry(await load({ forRecovery: true }), 200, start);
    raw = null;
    assert.deepEqual((await load()).items, []);
    await assert.rejects(run(Object.assign(new Error(), { code: 'IDEMPOTENCY_FAILED', status: 409 }), check));
    const saved = [...data.entries()];
    for (raw of [null, {}, { items: [] }, { ...page(), items: undefined }, page([], 1),
      { ...page(), pageNumber: 2 }, { ...page(), totalCount: -1 }, { ...page(), totalPages: 1 },
      { ...page(), hasNextPage: true }, page([null]), page([{ ...old, amount: '100' }]),
      page([{ ...old, requestedAt: 'invalid' }]), page([{ ...old, requestedAt: '1' }]),
      ...['0000-01-01T00:00:00Z', '2025-01-01T00:00:00+23:59', '2025-01-01T00:00:00-14:01',
        '2025-01-01T00:00:00+07:00', '2025-01-01T00:00:00', '2025-01-01T00:00:00.12345678Z',
        '2025-01-01T00:60:00Z', '2025-01-01T00:00:60Z'].map(requestedAt => page([{ ...old, requestedAt }])),
      page([{ ...old, requestedAt: '2025-02-30T00:00:00Z' }]),
      page([{ ...old, requestedAt: '2025-02-20T24:00:00Z' }]),
      page([old, { ...old, requestedAt: '2021-01-01T00:00:00Z' }]),
      page([{ amount: 200, requestedAt: new Date().toISOString() }])]) {
      await assert.rejects(run('unsafe', check), { code: 'OUTCOME_UNVERIFIED' });
      assert.deepEqual([...data.entries()], saved);
    }
    assert.equal(confirms, 0);
    assert.equal(keys.length, 1);
    raw = page();
    assert.equal(await run('verified', check), 'verified');
    assert.equal(confirms, 1);
    assert.notEqual(keys[0], keys[1]);
  }
});

test('switching account during history check suppresses confirmation and retry', async () => {
  const { run, switchUser, keys } = fixture(() => assert.fail('unexpected confirmation'));
  await assert.rejects(run(Object.assign(new Error(), { code: 'IDEMPOTENCY_FAILED', status: 409 })));
  await assert.rejects(run('unsafe', async () => { switchUser(); return true; }), { code: 'SESSION_CHANGED' });
  assert.equal(keys.length, 1);
});

test('API normalization preserves machine codes and maps them to distinct localized messages', async () => {
  const { toApiError } = await import('../src/shared/api/api.js');
  const messages = new Set();
  for (const code of ['IDEMPOTENCY_PROCESSING', 'IDEMPOTENCY_FAILED', 'IDEMPOTENCY_PAYLOAD_MISMATCH']) {
    const error = toApiError({ response: { status: code.endsWith('MISMATCH') ? 422 : 409, data: { code, message: 'internal' } } });
    assert.equal(error.code, code);
    messages.add(userFacingError(error));
  }
  assert.equal(messages.size, 3);
});

test('unknown result blocks modified intent and expired replay cannot recreate the mutation', async () => {
  const { run, keys, data } = fixture();
  await assert.rejects(run(new Error('timeout')), { code: 'OUTCOME_UNVERIFIED' });
  await assert.rejects(run('unsafe', undefined, 'other'), { code: 'IDEMPOTENCY_PAYLOAD_MISMATCH' });
  const [slot, saved] = [...data.entries()][0];
  data.set(slot, JSON.stringify({ ...JSON.parse(saved), startedAt: 1 }));
  await assert.rejects(run('unsafe'), { code: 'REPLAY_EXPIRED' });
  assert.equal(keys.length, 1);
});

test('declining a verified retry retains failed key and sends nothing', async () => {
  const { run, keys } = fixture(() => false);
  await assert.rejects(run(Object.assign(new Error(), { code: 'IDEMPOTENCY_FAILED', status: 409 })));
  await assert.rejects(run('unsafe'), { code: 'OUTCOME_UNVERIFIED' });
  assert.equal(keys.length, 1);
});

test('missing redirect does not count as successful payment initialization', () => {
  assert.throws(() => requirePaymentRedirect({}), { code: 'OUTCOME_UNVERIFIED' });
  assert.equal(requirePaymentRedirect({ paymentUrl: '/bank' }).paymentUrl, '/bank');
});

test('VNPay cannot replay after its one-hour retention window', async () => {
  const { run, keys, data } = fixture(undefined, VNPAY_RETENTION_HOURS);
  await assert.rejects(run(new Error('offline')));
  const [slot, saved] = [...data.entries()][0];
  data.set(slot, JSON.stringify({ ...JSON.parse(saved), startedAt: Date.now() - 3600000 }));
  await assert.rejects(run('unsafe'), { code: 'REPLAY_EXPIRED' });
  assert.equal(keys.length, 1);
});
