import test from 'node:test';
import assert from 'node:assert/strict';
import { idempotencyHeaders } from '../src/shared/api/idempotency.js';
import { createFinancialRunner, requirePaymentRedirect } from '../src/shared/api/financialRecovery.js';
import { userFacingError } from '../src/shared/utils/userFacingError.js';

test('financial request headers always contain a reusable idempotency key', () => {
  const generated = idempotencyHeaders()['Idempotency-Key'];
  assert.match(generated, /^[0-9a-f-]{36}$/i);
  assert.equal(idempotencyHeaders(generated)['Idempotency-Key'], generated);
});

const notApplied = async () => ({ state: 'notApplied' });
const unknown = async () => ({ state: 'unknown' });
const applied = async () => ({ state: 'applied', resultId: 'withdrawal-1' });
const failed = () => Object.assign(new Error(), { code: 'IDEMPOTENCY_FAILED', status: 409 });

function fixture(confirmRetry = () => true, endpoint = '/wallets/me/withdrawals') {
  let user = 'a';
  const data = new Map();
  const storage = { getItem: k => data.get(k), setItem: (k, v) => data.set(k, v), removeItem: k => data.delete(k) };
  const keys = [];
  const checks = [];
  const run = (result, check = unknown, accountNumber = 'secret') => {
    const runner = createFinancialRunner({
      storage, currentUser: () => user, confirmRetry,
      lookup: (key, path) => { checks.push({ key, path }); return check(key, path); },
    });
    return runner('a', 'withdraw', { accountNumber }, async key => {
      keys.push(key);
      assert.equal(JSON.parse([...data.values()][0]).key, key);
      if (result instanceof Error) throw result;
      return result;
    }, endpoint);
  };
  return { run, keys, checks, data, switchUser: () => { user = 'b'; } };
}

test('retry keeps one key, changed intent requires verification, success resets even for the same amount', async () => {
  const { run, keys, checks, data } = fixture();
  await assert.rejects(run(new Error('timeout'), unknown, 200000));
  await assert.rejects(run('unsafe', unknown, 200000));
  assert.equal(checks[1].key, keys[0]);
  await assert.rejects(run('unsafe', unknown, 300000), { code: 'IDEMPOTENCY_PAYLOAD_MISMATCH' });
  assert.equal(keys.length, 1);
  assert.equal(await run('fresh', notApplied, 300000), 'fresh');
  assert.notEqual(keys[0], keys[1]);
  assert.equal(data.size, 0);
  assert.equal(await run('next', unknown, 300000), 'next');
  assert.notEqual(keys[1], keys[2]);
  assert.equal(new Set(keys).size, 3);
});

test('lost response, processing and committed receipt share a key across remounts', async () => {
  const { run, keys, checks, data } = fixture();
  await assert.rejects(run(new Error('offline')));
  assert.doesNotMatch([...data.values()].join(), /secret/);
  await assert.rejects(run('unsafe', async () => ({ state: 'processing' })), { code: 'IDEMPOTENCY_PROCESSING' });
  assert.deepEqual(await run('unsafe', applied), { recovered: true, id: 'withdrawal-1' });
  assert.equal(new Set(keys).size, 1);
  assert.equal(keys.length, 1);
  assert.deepEqual(checks.map(c => c.key), [keys[0], keys[0], keys[0]]);
  assert.equal(data.size, 0);
});

test('failed attempt needs verified state and separate confirmation before another mutation', async () => {
  const { run, keys } = fixture();
  await assert.rejects(run(failed()));
  await assert.rejects(run('unsafe', async () => false));
  await assert.rejects(run('unsafe', async () => { throw new Error('offline'); }));
  assert.equal(keys.length, 1);
  assert.equal(await run('verified', notApplied), 'verified');
  assert.notEqual(keys[0], keys[1]);
});

test('business conflict is preserved, does not itself trigger another mutation', async () => {
  const { run, keys, checks } = fixture();
  const conflict = Object.assign(new Error('business'), { status: 409 });
  await assert.rejects(run(conflict), err => err === conflict);
  assert.equal(keys.length, 1);
  assert.equal(userFacingError(conflict, 'business'), 'business');
  await assert.rejects(run('replay', unknown));
  assert.equal(keys.length, 1);
  assert.equal(keys[0], checks[0].key);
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

test('only a terminal server verdict allows a restart regardless of history, clock skew or balance', async t => {
  const start = Date.now();
  t.mock.method(Date, 'now', () => start + 120000);
  const row = (amount, age) => ({ amount, requestedAt: new Date(start - age).toISOString() });
  for (const history of [page([row(200, 0)]), page([row(200, 60000)]), page([row(100, 0), row(100, 60000)], 3),
    page([row(100, 0), row(200, 60001)], 3), page(), null, page([row(100, 500000)])]) {
    const { run, keys, checks, data } = fixture();
    await assert.rejects(run(failed()));
    await assert.rejects(run('unsafe', async () => ({ history, availableBalance: 200 })), { code: 'OUTCOME_UNVERIFIED' });
    assert.equal(checks[1].key, keys[0]);
    assert.equal(keys.length, 1);
    assert.equal((await run('unsafe', applied)).id, 'withdrawal-1');
    assert.equal(data.size, 0);
    assert.equal(keys.length, 1);
  }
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
    const check = async () => raw;
    raw = null;
    assert.deepEqual((await load()).items, []);
    await assert.rejects(run(failed(), check));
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
    await assert.rejects(run('unsafe', check), { code: 'OUTCOME_UNVERIFIED' });
    assert.equal(keys.length, 1);
    assert.equal(await run('verified', notApplied), 'verified');
    assert.equal(confirms, 1);
    assert.notEqual(keys[0], keys[1]);
  }
});

test('switching account during outcome check suppresses confirmation and retry', async () => {
  const { run, switchUser, keys } = fixture(() => assert.fail('unexpected confirmation'));
  await assert.rejects(run(failed()));
  await assert.rejects(run('unsafe', async () => { switchUser(); return { state: 'notApplied' }; }), { code: 'SESSION_CHANGED' });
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
  await assert.rejects(run('unsafe'), { code: 'OUTCOME_UNVERIFIED' });
  assert.equal(keys.length, 1);
});

test('declining a verified retry retains failed key and sends nothing', async () => {
  const { run, keys } = fixture(() => false);
  await assert.rejects(run(failed()));
  await assert.rejects(run('unsafe', notApplied), { code: 'RETRY_CANCELLED' });
  assert.equal(keys.length, 1);
});

test('missing redirect does not count as successful payment initialization', () => {
  assert.throws(() => requirePaymentRedirect({}), { code: 'OUTCOME_UNVERIFIED' });
  assert.equal(requirePaymentRedirect({ paymentUrl: '/bank' }).paymentUrl, '/bank');
});

test('VNPay cannot replay after its one-hour retention window', async () => {
  const { run, keys, data } = fixture(undefined, '/wallets/me/top-up/vnpay');
  await assert.rejects(run(new Error('offline')));
  const [slot, saved] = [...data.entries()][0];
  data.set(slot, JSON.stringify({ ...JSON.parse(saved), startedAt: Date.now() - 3600000 }));
  await assert.rejects(run('unsafe'), { code: 'OUTCOME_UNVERIFIED' });
  assert.equal(keys.length, 1);
});

test('reordered nested properties recover the committed intent without another POST', async () => {
  const { run, keys, data } = fixture();
  await assert.rejects(run(new Error('timeout'), async () => null, { a: 1, b: [2, 3] }));
  const saved = JSON.parse([...data.values()][0]);
  const result = await run('duplicate', async key => {
    assert.equal(key, saved.key);
    return { state: 'applied', resultId: 'withdrawal-1' };
  }, { b: [2, 3], a: 1 });
  assert.deepEqual(result, { id: 'withdrawal-1', recovered: true });
  assert.equal(keys.length, 1);
  assert.equal(data.size, 0);
});

test('reordering array elements changes the intent, reordering object fields does not', async () => {
  const { run, keys, checks } = fixture();
  await assert.rejects(run(new Error(), unknown, [{ a: 1, b: 2 }, 3]));
  await assert.rejects(run('unsafe', unknown, [3, { a: 1, b: 2 }]), { code: 'IDEMPOTENCY_PAYLOAD_MISMATCH' });
  await assert.rejects(run('unsafe', unknown, [{ b: 2, a: 1 }, 3]), { code: 'OUTCOME_UNVERIFIED' });
  assert.equal(checks[2].key, keys[0]);
  assert.equal(keys.length, 1);
});

test('confirmed commit immediately resolves a failed response without resubmitting', async () => {
  const { run, keys, data } = fixture(() => assert.fail('should not confirm'));
  assert.equal((await run(failed(), applied)).id, 'withdrawal-1');
  assert.equal(data.size, 0);
  assert.equal(keys.length, 1);
});

test('VNPay recovers only a valid URL and never interprets initialization as payment', async () => {
  for (const path of ['/payments/vnpay/create-url', '/wallets/me/top-up/vnpay']) {
    const { run, keys, checks, data } = fixture(undefined, path);
    await assert.rejects(run(new Error('lost')));
    assert.deepEqual(await run('unsafe', async () => ({ state: 'applied', resultId: 'invoice', paymentUrl: '/bank' })), { paymentUrl: '/bank' });
    assert.deepEqual(checks[1], { key: keys[0], path });
    assert.equal(data.size, 0);
    assert.equal(keys.length, 1);
    await assert.rejects(run(new Error('lost'), applied), { code: 'PAYMENT_REQUEST_CREATED' });
    assert.equal(data.size, 0);
    assert.equal(keys.length, 2);
    assert.notEqual(keys[0], keys[1]);
  }
});

test('two accounts and two operations retain independent keys without sharing bank data', async () => {
  let user = 'student1';
  const records = new Map();
  const posts = [];
  const checked = [];
  const run = createFinancialRunner({
    storage: {
      getItem: slot => records.get(slot),
      setItem: (slot, value) => records.set(slot, value),
      removeItem: slot => records.delete(slot),
    },
    currentUser: () => user,
    confirmRetry: () => assert.fail('unexpected restart'),
    lookup: async key => { checked.push(key); return { state: 'unknown' }; },
  });
  const send = async key => { posts.push(key); throw new Error('offline'); };
  const request = () => run(user, 'student-withdraw', { accountNumber: 'hidden' }, send, '/wallets/me/withdrawals');
  await assert.rejects(request());
  user = 'student2';
  await assert.rejects(request());
  await assert.rejects(run(user, 'student-top-up', 200000, send, '/wallets/me/top-up/vnpay'));
  user = 'student1';
  await assert.rejects(request());
  assert.equal(records.size, 3);
  assert.equal(posts.length, 3);
  assert.equal(new Set(posts).size, 3);
  assert.deepEqual(checked, [...posts, posts[0]]);
  assert.doesNotMatch([...records.values()].join(), /hidden/);
});

test('a changed form can acknowledge a previous commit without posting the new values', async () => {
  const { run, keys, data } = fixture();
  await assert.rejects(run(new Error('timeout')));
  await assert.rejects(run('unsafe', applied, 'changed'), {
    code: 'PREVIOUS_REQUEST_APPLIED', resultId: 'withdrawal-1',
  });
  assert.equal(data.size, 0);
  assert.equal(keys.length, 1);
  await run('next', unknown, 'changed');
  assert.equal(keys.length, 2);
  assert.notEqual(keys[1], keys[0]);
});
