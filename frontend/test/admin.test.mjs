import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { adminActionQueues } from '../src/features/admin/utils/adminActionQueues.js';
import { api } from '../src/shared/api/api.js';
import adminService from '../src/features/admin/api/admin.service.js';
import studentWalletService from '../src/features/student-wallets/api/studentWallet.service.js';
import { URLSearchParams, URL } from 'node:url';
import { transactionStatus, transactionFilters } from '../src/features/admin/utils/adminTransactions.js';
import { adminWorkspaceDestination } from '../src/features/admin/utils/adminWorkspaceNavigation.js';
import { filterApplications } from '../src/features/admin/utils/applicationReview.js';
import { auditAction, auditTime, auditRecordedFields, auditJsonTokens, parseAuditPayload, auditTarget, shortenAuditId } from '../src/features/admin/utils/auditPresentation.js';
import { statementIssues } from '../src/features/tutor-wallets/utils/walletStatement.js';
import { coursePaymentSource } from '../src/features/checkout/utils/coursePaymentSource.js';
import { includeActiveConversation } from '../src/features/conversations/utils/chatInbox.js';
import { appendToast } from '../src/shared/utils/toastQueue.js';
import { compactRevenue, revenueMonthLabel, revenueMonthLink, revenueNumber, revenuePeriodTotal, revenueScale } from '../src/features/admin/utils/revenuePresentation.js';

describe('adminActionQueues', () => {
  test('pending work links keep role, manual topup eligibility and external refund scope', () => {
    const queues = adminActionQueues({ pendingWithdrawalsCount: 2, pendingStudentWithdrawalsCount: 3, reviewableTopUpsCount: 5, outstandingRefundsCount: 7, pendingTutorsCount: 11, openReportsCount: 13, openDisputesCount: 17 });
    const student = queues.find(q => q.count === 3), tutor = queues.find(q => q.count === 2);
    assert.match(student.path, /audience=student&status=Pending/);
    assert.match(tutor.path, /audience=tutor&status=Pending/);
    assert.match(queues.find(q => q.count === 5).path, /status=Pending&reviewableOnly=true/);
    assert.match(queues.find(q => q.count === 7).path, /type=StudentRefund&settlementRequired=true/);
    assert.match(queues.find(q => q.count === 11).path, /tab=applications&status=Pending/);
    assert.equal(new Set(queues.map(q => q.path)).size, queues.length);
    assert.deepEqual(adminActionQueues(null), []);
  });
});

describe('adminTransactions', () => {
  test('transaction states distinguish escrow, settled payouts, refunds and actual failures', () => {
    assert.deepEqual(transactionStatus({ status: 'Held', type: 'BookingPayment' }), { label: 'Đang giữ học phí', tone: 'holding' });
    assert.equal(transactionStatus({ status: 'Pending' }).tone, 'blue');
    assert.equal(transactionStatus({ status: 'Failed' }).tone, 'danger');
    assert.equal(transactionStatus({ status: 'Succeeded', type: 'BookingPayment' }).label, 'Đã thanh toán');
    assert.equal(transactionStatus({ status: 'Succeeded', type: 'SessionPayoutCredit' }).label, 'Thành công');
    assert.equal(transactionStatus({ status: 'Succeeded', type: 'SessionPayoutCredit', releasedAt: '2026-11-04T00:00:00Z' }).label, 'Đã giải ngân');
    assert.equal(transactionStatus({ status: 'Succeeded', type: 'StudentRefund' }).label, 'Đã hoàn tiền');
    assert.equal(transactionStatus({ status: 'Succeeded', type: 'PlatformFeeReversal' }).label, 'Đã hoàn phí');
    assert.equal(transactionStatus({ status: 'unknown' }).tone, 'neutral');
  });

  test('opening reconciliation does not change list filters and pagination preserves the booking scope', () => {
    const filters = transactionFilters(new URLSearchParams('search=Vy&type=StudentRefund&sort=AmountAsc&fromDate=2026-11-03&toDate=2026-11-04&bookingId=booking&transactionId=detail&page=3'));
    assert.deepEqual(filters, { search: 'Vy', fromDate: '2026-11-03', toDate: '2026-11-04', type: 'StudentRefund', sort: 'AmountAsc', bookingId: 'booking' });
  });
});

describe('adminWorkspaceNavigation', () => {
  test('application deep links preserve record, filters and pagination in the new people tab', () => {
    const result = new URL(adminWorkspaceDestination('/admin/tutor-applications', '?applicationId=abc&status=Pending&page=2'), 'https://local.test');
    assert.equal(result.pathname, '/admin/users');
    assert.equal(result.searchParams.get('tab'), 'applications');
    assert.equal(result.searchParams.get('applicationId'), 'abc');
    assert.equal(result.searchParams.get('page'), '2');
    assert.equal(result.searchParams.get('status'), 'Pending');
  });
  test('student withdrawal links preserve the student scope and normalize legacy identifiers', () => {
    for (const [path, search] of [['/admin/student-wallets', '?tab=withdrawals&recordId=abc&status=Pending'], ['/admin/student-withdrawals', '?withdrawalId=abc&status=Pending']]) {
      const result = new URL(adminWorkspaceDestination(path, search), 'https://local.test');
      assert.equal(result.pathname, '/admin/withdrawals');
      assert.equal(result.searchParams.get('audience'), 'student');
      assert.equal(result.searchParams.get('recordId'), 'abc');
      assert.equal(result.searchParams.get('status'), 'Pending');
      assert.equal(result.searchParams.has('tab'), false);
    }
    assert.equal(adminWorkspaceDestination('/admin/student-wallets', '?tab=topups'), null);
  });
});

describe('applicationReview', () => {
  const items = [
    { id: '1', userFullName: 'Đặng Hoàng Nam', subject: 'Toán', degreeLevel: 'Thạc sĩ', status: 'Pending', submittedAt: '2026-11-03T17:30:00' },
    { id: '2', userFullName: 'Hà', subject: 'Vật lý', degreeLevel: 'Tiến sĩ', status: 'Approved', submittedAt: '2026-11-03T16:59:00Z' },
    { id: '3', userEmail: 'teacher@example.invalid', status: 'Rejected', submittedAt: null },
  ];
  test('application filters search Vietnamese names and subjects without diacritics and preserve status scope', () => {
    assert.deepEqual(filterApplications(items, { search: 'dang hoang' }).map(x => x.id), ['1']);
    assert.deepEqual(filterApplications(items, { search: 'vat ly', status: 'Approved' }).map(x => x.id), ['2']);
    assert.equal(filterApplications(items, { search: 'vat ly', status: 'Pending' }).length, 0);
    assert.deepEqual(filterApplications(items, { subject: 'Toán', education: 'Thạc sĩ' }).map(x => x.id), ['1']);
  });
  test('submission filters use Vietnam calendar days, UTC timestamps without suffix, and exclude missing dates', () => {
    const now = Date.parse('2026-11-04T03:00:00Z');
    assert.deepEqual(filterApplications(items, { date: 'today' }, now).map(x => x.id), ['1']);
    assert.deepEqual(filterApplications(items, { date: '7days' }, now).map(x => x.id), ['1', '2']);
    assert.equal(filterApplications([{ submittedAt: '2026-11-05T01:00:00Z' }], { date: 'today' }, now).length, 0);
  });
});

describe('auditPresentation', () => {
  test('audit labels classify exact events without guessing unknown outcomes', () => {
    assert.equal(auditAction('ADMIN_CONVERSATION_INSPECTED').kind, 'access');
    assert.equal(auditAction('USER_UNBANNED').kind, 'confirmation');
    assert.equal(auditAction('UnknownFailedEvent').kind, 'other');
    assert.notEqual(auditAction('ADMIN_CONVERSATION_INSPECTED').title, 'ADMIN_CONVERSATION_INSPECTED');
    assert.equal(shortenAuditId('corr-12345678901234567890123456789'), 'corr-12345…456789');
  });
  test('audit payload preserves zero results and exact reasons rather than inferring viewed conversations', () => {
    const reason = '  Original reason\nwith details  ';
    const fields = auditRecordedFields(JSON.stringify({ returnedCount: 0, operationalReason: reason, secret: 'hidden' }));
    assert.equal(fields.find(f => f.key === 'returnedCount').value, '0');
    assert.equal(fields.find(f => f.key === 'operationalReason').value, reason);
    assert.equal(fields.length, 2);
  });
  test('JSON highlighting retains original copy and complete safe text for valid and legacy payloads', () => {
    for (const raw of [' {"reason":"<script>alert(1)</script>","value":-1.2,"ok":true} ', '[null,false,12]', 'null', '"legacy string"', 'unstructured legacy <b>text</b>']) {
      const parsed = parseAuditPayload(raw);
      assert.equal(parsed.original, raw);
      assert.equal(auditJsonTokens(raw).map(t => t.text).join(''), parsed.pretty);
    }
    assert.equal(parseAuditPayload('old raw text').valid, false);
  });
  test('Vietnam time defaults correctly across midnight and UTC can be selected', () => {
    assert.match(auditTime('2026-11-03T18:00:00'), /04\/11\/2026/);
    assert.match(auditTime('2026-11-03T18:00:00'), /01:00:00/);
    assert.match(auditTime('2026-11-03T18:00:00Z', 'utc'), /18:00:00/);
  });
  test('related routes require supported entities and valid case identifiers', () => {
    const id = '11111111-2222-4333-8444-555555555555';
    assert.equal(auditTarget({ entityName: 'Dispute', entityId: id }), `/admin/disputes/${id}`);
    assert.equal(auditTarget({ entityName: 'Conversation', entityId: 'list', newValuesJson: JSON.stringify({ disputeId: id }) }), `/admin/conversations?disputeId=${id}`);
    assert.equal(auditTarget({ entityName: 'Conversation', entityId: id }), null);
    assert.equal(auditTarget({ entityName: 'Dispute', entityId: 'javascript:alert(1)' }), null);
    assert.equal(auditTarget({ entityName: 'Unknown', entityId: id }), null);
  });
});

describe('auditRegression', () => {
  test('wallet flags repeated fictitious balances instead of deriving replacement history', () => {
    const rows = [500000, 3700000, 3300000, 1300000].map((amount, i) => ({
      id: String(i), amount, direction: i === 0 ? 'Credit' : 'Debit', balanceBefore: 0, balanceAfter: 500000,
    }));
    assert.deepEqual([...statementIssues(rows, { availableBalance: 3900000 })].sort(), ['0', '1', '2', '3']);
    assert.equal(rows[0].balanceAfter, 500000);
  });

  test('wallet validates arithmetic, continuity, zero balances, and page boundaries', () => {
    const rows = [
      { id: 'new', amount: 500000, direction: 'Credit', balanceBefore: 3400000, balanceAfter: 3900000 },
      { id: 'old', amount: 3700000, direction: 'Debit', balanceBefore: 7100000, balanceAfter: 3400000 },
    ];
    assert.equal(statementIssues(rows, { availableBalance: 3900000 }).size, 0);
    assert.equal(statementIssues([rows[1]], { availableBalance: 3900000 }, 2).size, 0);
    assert.equal(statementIssues([{ id: 'zero', amount: 500, direction: 'Debit', balanceBefore: 500, balanceAfter: 0 }], { availableBalance: 0 }).size, 0);
    assert.equal(statementIssues([{ id: 'unknown', amount: 500, direction: 'Debit', balanceAfter: null }], {}).has('unknown'), true);
  });

  test('withdrawal settlement uses the reserved balance and does not break available-balance continuity', () => {
    const rows = [
      { id: 'settled', type: 'WithdrawalSuccessSettlement', amount: 500, direction: 'Debit', balanceBefore: 500, balanceAfter: 0 },
      { id: 'reserve', type: 'WithdrawalDebit', amount: 500, direction: 'Debit', balanceBefore: 1000, balanceAfter: 500 },
    ];
    assert.equal(statementIssues(rows, { availableBalance: 500, withdrawingBalance: 0 }).size, 0);
  });

  test('course payment source uses explicit evidence and keeps unknown payments unknown', () => {
    assert.equal(coursePaymentSource({ paymentSource: 'StudentWallet', paymentGatewayRef: null }), 'Ví học viên');
    assert.equal(coursePaymentSource({ paymentSource: 'VnPay' }), 'VNPAY');
    assert.equal(coursePaymentSource({ paymentGatewayRef: 'STUDENT_WALLET:booking' }), 'Ví học viên');
    assert.equal(coursePaymentSource({ status: 'Held' }), 'Chưa có thông tin');
  });

  test('opened empty conversation is visible immediately and is never duplicated', () => {
    const opened = { id: 'new', lastMessageId: null, tutorName: 'Tutor' };
    assert.deepEqual(includeActiveConversation([], opened), [opened]);
    assert.deepEqual(includeActiveConversation([opened], opened), [opened]);
    assert.deepEqual(includeActiveConversation([], null), []);
  });

  test('each new toast replaces the previous toast, including custom content', () => {
    let queue = [];
    for (let id = 0; id < 5; id++) queue = appendToast(queue, { id, type: 'success', content: 'Saved' });
    assert.equal(queue.length, 1); assert.equal(queue[0].id, 4);
    const undo = { type: 'undo-element' };
    queue = appendToast(queue, { id: 5, type: 'success', content: undo });
    queue = appendToast(queue, { id: 6, type: 'info', content: 'Next' });
    queue = appendToast(queue, { id: 7, type: 'error', content: 'Error' });
    assert.equal(queue.length, 1); assert.equal(queue[0].content, 'Error');
  });
});

describe('revenuePresentation', () => {
  test('missing revenue is distinct from zero and net fee reversals remain negative', () => {
    for (const value of [null, undefined, '', ' ', NaN, Infinity, false]) assert.equal(revenueNumber(value), null);
    assert.equal(revenueNumber(0), 0);
    assert.equal(revenueNumber('-80000'), -80000);
    assert.equal(revenuePeriodTotal([{ platformRevenue: 100000 }, { platformRevenue: -80000 }]), 20000);
    assert.equal(revenuePeriodTotal([{ platformRevenue: 0 }]), 0);
    assert.equal(revenuePeriodTotal([{ platformRevenue: 100000 }, { platformRevenue: null }]), null);
    assert.equal(revenuePeriodTotal([]), null);
    assert.equal(compactRevenue(4210000), '4,21 triệu ₫');
    assert.equal(compactRevenue(null), '—');
  });

  test('chart scale includes zero and both sides of signed revenue without inflating zero months', () => {
    const scale = revenueScale([{ platformRevenue: 4210000 }, { platformRevenue: -200000 }, { platformRevenue: null }]);
    assert.ok(scale.max >= 4210000 && scale.min <= -200000);
    assert.ok(scale.ticks.includes(0));
    assert.ok(scale.ticks.every(value => value >= scale.min && value <= scale.max));
    assert.deepEqual(revenueScale([{ platformRevenue: 0 }]), { min: 0, max: 1, ticks: [0] });
    assert.equal(revenueScale([{ platformRevenue: -100 }]).max, 0);
  });

  test('month drill-down uses inclusive Vietnam calendar dates including leap years and December', () => {
    assert.equal(revenueMonthLabel('2026-11'), '11/2026');
    assert.equal(revenueMonthLink('2024-02'), '/admin/transactions?fromDate=2024-02-01&toDate=2024-02-29&sort=Oldest');
    assert.equal(revenueMonthLink('2026-12'), '/admin/transactions?fromDate=2026-12-01&toDate=2026-12-31&sort=Oldest');
    assert.equal(revenueMonthLink('2026-13'), null);
    assert.equal(revenueMonthLabel(null), '—');
  });
});

describe('unifiedAdminWithdrawals', () => {
  test('adminService forwards role and recordId filters and normalizes ownerRole', async t => {
    const calls = [];
    t.mock.method(api, 'get', async (path, options) => {
      calls.push({ path, options });
      if (path === '/admin/withdrawals') {
        return {
          items: [{
            id: 'w-student',
            walletId: 'wallet-1',
            studentProfileId: 'sp-1',
            ownerRole: 'Student',
            tutorName: 'Nguyen An',
            tutorEmail: 'an@test.local',
            amount: 150000,
            status: 'Pending',
          }],
          totalCount: 1,
        };
      }
      return { pendingCount: 1, processingCount: 0, totalCount: 1 };
    });

    const list = await adminService.getWithdrawals({ role: 'Student', status: 'Pending', recordId: 'w-student', pageNumber: 1, pageSize: 10 });
    await adminService.getWithdrawalSummary({ role: 'Student' });
    await adminService.getWithdrawalSummary();

    assert.equal(calls[0].path, '/admin/withdrawals');
    assert.deepEqual(calls[0].options.params, { pageNumber: 1, pageSize: 10, search: undefined, status: 'Pending', role: 'Student', recordId: 'w-student' });
    assert.equal(list.items[0].ownerRole, 'Student');
    assert.equal(list.items[0].studentProfileId, 'sp-1');
    assert.equal(list.items[0].tutorName, 'Nguyen An');

    assert.equal(calls[1].path, '/admin/withdrawals/summary');
    assert.deepEqual(calls[1].options, { params: { role: 'Student' } });
    assert.equal(calls[2].path, '/admin/withdrawals/summary');
    assert.equal(calls[2].options, undefined);
  });

  test('studentWalletService no longer exposes legacy admin withdrawal methods', () => {
    assert.equal(studentWalletService.adminGetWithdrawals, undefined);
    assert.equal(studentWalletService.adminProcessWithdrawal, undefined);
    assert.equal(studentWalletService.adminCompleteWithdrawal, undefined);
    assert.equal(studentWalletService.adminFailWithdrawal, undefined);
  });
});
