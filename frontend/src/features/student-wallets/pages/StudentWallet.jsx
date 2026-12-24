import React, { useState, useEffect, useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import studentWalletService from '@/features/student-wallets/api/studentWallet.service';
import { studentWalletKeys, useStudentWallet } from '@/features/student-wallets/hooks/useStudentWallet';
import { useMyEnrollments } from '@/features/enrollments/hooks/useMyEnrollments';
import { formatDateTime } from '@/shared/utils/formatters';
import Money from '@/shared/components/ui/Money';
import { TableSkeleton } from '@/shared/components/common/Skeleton';
import ErrorState from '@/shared/components/common/ErrorState';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Tabs from '@/shared/components/ui/Tabs';
import { useToast } from '@/shared/components/ui/Toast';
import DataTable from '@/shared/components/common/DataTable';
import SignedAmount from '@/shared/components/common/SignedAmount';
import StateBadge from '@/shared/components/common/StateBadge';
import paymentService from '@/features/payments/api/payment.service';
import CoursePaymentHistoryRow from '@/features/checkout/components/CoursePaymentHistoryRow';
import { statementIssues } from '@/features/tutor-wallets/utils/walletStatement';
import {
  walletTransactionBucketLabel,
  walletTransactionDirection,
  walletTransactionLabel,
} from '@/shared/utils/walletLedger';

const PAGE_SIZE = 15;
const HISTORY_TABS = [{ key: 'wallet', label: 'Giao dịch ví' }, { key: 'payments', label: 'Thanh toán khóa học' }];
const TABS = [
  { key: 'statement', label: 'Tất cả' },
  { key: 'topups', label: 'Nạp tiền' },
  { key: 'withdrawals', label: 'Rút tiền' },
];
const COLUMNS = {
  payments: [
    { key: 'course', label: 'Gói học' },
    { key: 'source', label: 'Nguồn thanh toán' },
    { key: 'amount', label: 'Số tiền', align: 'right' },
    { key: 'payment', label: 'Thanh toán' },
    { key: 'escrow', label: 'Học phí hợp đồng' },
  ],
  statement: [
    { key: 'type', label: 'Giao dịch' },
    { key: 'time', label: 'Thời gian' },
    { key: 'amount', label: 'Số tiền', align: 'right' },
    { key: 'balance', label: 'Số dư sau', align: 'right' },
  ],
  topups: [
    { key: 'ref', label: 'Mã chuyển khoản' },
    { key: 'time', label: 'Thời gian' },
    { key: 'amount', label: 'Số tiền', align: 'right' },
    { key: 'status', label: 'Trạng thái' },
    { key: 'note', label: 'Chi tiết' },
  ],
  withdrawals: [
    { key: 'account', label: 'Tài khoản nhận' },
    { key: 'time', label: 'Thời gian' },
    { key: 'amount', label: 'Số tiền', align: 'right' },
    { key: 'status', label: 'Trạng thái' },
    { key: 'note', label: 'Chi tiết' },
  ],
};
const EMPTY = {
  payments: { title: 'Chưa có thanh toán khóa học', description: 'Các lần thanh toán gói học qua VNPAY hoặc Ví học viên sẽ xuất hiện tại đây.' },
  statement: { title: 'Chưa có giao dịch nào', description: 'Các thay đổi số dư trong ví sẽ được ghi nhận tại đây.' },
  topups: { title: 'Chưa có yêu cầu nạp tiền', description: 'Bạn có thể nạp tiền để thanh toán các gói học trên TutorHub.' },
  withdrawals: { title: 'Chưa có yêu cầu rút tiền', description: 'Các yêu cầu chuyển tiền về tài khoản ngân hàng sẽ xuất hiện tại đây.' },
};

// Tất cả lấy biến động ví; hai tab còn lại lấy yêu cầu, kể cả yêu cầu đang xử lý.
export default function StudentWallet() {
  const toast = useToast();
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);
  const [searchParams, setSearchParams] = useSearchParams();
  const requestedTab = searchParams.get('tab');
  const activeTab = Object.hasOwn(EMPTY, requestedTab) ? requestedTab : 'statement';
  const recordId = searchParams.get('recordId');
  const bookingId = searchParams.get('bookingId');
  const matchesTarget = item => Boolean(recordId && item.id === recordId) || Boolean(bookingId && item.bookingId === bookingId);
  const [page, setPage] = useState(1);

  useEffect(() => {
    if (['statement', 'payments', 'topups', 'withdrawals'].includes(requestedTab)) {
      setPage(1);
    }
  }, [requestedTab, recordId, bookingId]);

  const walletQuery = useStudentWallet(userId);
  const enrollmentsQuery = useMyEnrollments(userId, activeTab === 'payments');

  const historyQuery = useQuery({
    queryKey: studentWalletKeys.history(userId, activeTab, page, recordId, bookingId),
    enabled: Boolean(userId),
    queryFn: async ({ signal }) => {
      if (activeTab === 'payments') {
        return paymentService.getMyCoursePayments({ pageNumber: page, pageSize: PAGE_SIZE, recordId, bookingId, signal });
      }
      if (activeTab === 'statement') {
        return studentWalletService.getStatement({ pageNumber: page, pageSize: PAGE_SIZE, recordId, signal });
      }
      if (activeTab === 'topups') {
        return studentWalletService.getMyTopUpRequests({ pageNumber: page, pageSize: PAGE_SIZE, recordId, signal });
      }
      return studentWalletService.getMyWithdrawals({ pageNumber: page, pageSize: PAGE_SIZE, recordId, signal });
    },
  });

  const wallet = walletQuery.data ?? null;
  const loadingWallet = walletQuery.isPending;
  const refreshingWallet = walletQuery.isFetching && !walletQuery.isPending;
  const error = walletQuery.error;

  const history = useMemo(() => {
    if (!historyQuery.data) return null;
    if (activeTab !== 'payments') return historyQuery.data;
    const byBooking = new Map((enrollmentsQuery.data?.items || []).map(item => [item.bookingId, item]));
    return {
      ...historyQuery.data,
      items: (historyQuery.data.items || []).map(item => ({ ...item, enrollment: byBooking.get(item.bookingId) || null })),
    };
  }, [activeTab, historyQuery.data, enrollmentsQuery.data]);

  const historyLoading = historyQuery.isPending;
  const historyError = historyQuery.error;

  useEffect(() => {
    if (historyLoading || !history) return;
    const item = history.items.find(value => (recordId && value.id === recordId) || (bookingId && value.bookingId === bookingId));
    if (item) document.getElementById(`wallet-record-${item.id}`)?.scrollIntoView({ block: 'center', behavior: 'auto' });
  }, [history, historyLoading, recordId, bookingId]);

  const copyReference = async (reference) => {
    try {
      await navigator.clipboard.writeText(reference);
      toast.success('Đã sao chép mã chuyển khoản.');
    } catch { toast.error('Chưa thể sao chép. Bạn có thể chọn và sao chép mã chuyển khoản.'); }
  };

  const clearTargetFilter = () => {
    const next = new URLSearchParams(searchParams);
    next.delete('recordId');
    next.delete('bookingId');
    setSearchParams(next, { replace: true });
    setPage(1);
  };

  const goToPage = (nextPage) => {
    if (recordId || bookingId) {
      const next = new URLSearchParams(searchParams);
      next.delete('recordId');
      next.delete('bookingId');
      setSearchParams(next, { replace: true });
    }
    setPage(nextPage);
  };

  if (loadingWallet) {
    return (
      <div role="status" aria-label="Đang tải ví học viên" className="mx-auto max-w-[1200px] space-y-6">
        <div className="h-5 w-40 rounded bg-neutral-200 motion-safe:animate-pulse" />
        <div className="h-14 w-64 rounded bg-neutral-100 motion-safe:animate-pulse" />
        <div className="grid gap-4 lg:grid-cols-2">
          <Card variant="outlined" padding="lg" className="space-y-5 rounded-2xl">
            <div className="h-5 w-36 rounded bg-neutral-100 motion-safe:animate-pulse" />
            <div className="h-10 w-56 rounded bg-neutral-100 motion-safe:animate-pulse" />
            <div className="h-11 w-64 max-w-full rounded bg-neutral-100 motion-safe:animate-pulse" />
          </Card>
          <div className="grid gap-4 sm:grid-cols-2">
            {[0, 1].map(key => <Card key={key} variant="outlined" padding="lg" className="space-y-5 rounded-2xl"><div className="h-5 rounded bg-neutral-100 motion-safe:animate-pulse" /><div className="h-8 rounded bg-neutral-100 motion-safe:animate-pulse" /></Card>)}
          </div>
        </div>
        <Card variant="outlined" padding="lg" className="rounded-2xl"><TableSkeleton rows={4} /></Card>
      </div>
    );
  }
  if (error || !wallet) {
    return <div className="mx-auto max-w-[1200px] py-12"><ErrorState error={error} title="Không thể tải Ví học viên" onRetry={() => walletQuery.refetch()} /></div>;
  }

  const items = history?.items || [];
  const balanceIssues = activeTab === 'statement' ? statementIssues(items, wallet, page) : new Set();
  const empty = EMPTY[activeTab];
  const total = history?.totalCount ?? 0;
  const changeTab = key => {
    if (key === activeTab) return;
    const next = new URLSearchParams(searchParams);
    next.set('tab', key); next.delete('recordId'); next.delete('bookingId');
    setSearchParams(next, { replace: true });
    setPage(1);
  };

  return (
    <div className="mx-auto max-w-[1200px] space-y-6">
      <nav aria-label="Đường dẫn ví học viên" className="text-caption text-fg-secondary">
        <ol className="flex items-center gap-2">
          <li><Link to="/student/dashboard" className="hover:text-primary focus-visible:underline">Bàn học</Link></li>
          <li aria-hidden="true">/</li>
          <li aria-current="page" className="font-medium text-fg">Ví học viên</li>
        </ol>
      </nav>
      <header>
        <h1 className="text-headline-page text-fg tracking-tight">Ví học viên</h1>
        <p className="mt-1 text-body-reg text-fg-secondary">Quản lý số dư và theo dõi các giao dịch của bạn.</p>
      </header>

      <section aria-label="Số dư ví" className="grid gap-4 lg:grid-cols-2">
        <Card padding="lg" variant="outlined" className="rounded-2xl bg-brand-primary-50/60">
          <div className="flex items-center justify-between gap-2 text-primary">
            <div className="flex items-center gap-2">
              <Icon name="account_balance_wallet" size="sm" />
              <h2 className="text-caption font-semibold">Số dư khả dụng</h2>
            </div>
            {refreshingWallet && (
              <span role="status" className="text-[11px] font-medium text-fg-secondary">Đang cập nhật…</span>
            )}
          </div>
          <p className="mt-3 text-[32px] font-bold leading-tight text-fg"><Money value={wallet.availableBalance} /></p>
          <p className="mt-2 text-caption text-fg-secondary">Có thể sử dụng để thanh toán hoặc rút về ngân hàng.</p>
          <div className="mt-5 flex flex-wrap gap-3">
            <Button as={Link} to="/student/wallet/topup" icon={<Icon name="add_circle" size="sm" />}>Nạp tiền</Button>
            <Button as={Link} to="/student/wallet/withdraw" variant="outline" icon={<Icon name="payments" size="sm" />}>Rút tiền</Button>
          </div>
        </Card>
        <div className="grid gap-4 sm:grid-cols-2">
          <Card padding="lg" variant="outlined" className="rounded-2xl">
            <h2 className="text-caption font-medium text-fg-secondary">Đang chờ rút</h2>
            <p className="mt-4 text-[26px] font-semibold leading-tight text-fg"><Money value={wallet.withdrawingBalance} /></p>
            <p className="mt-3 text-caption leading-relaxed text-fg-secondary">Đã tạm giữ để xử lý yêu cầu chuyển tiền.</p>
          </Card>
          <Card padding="lg" variant="outlined" className="rounded-2xl">
            <h2 className="text-caption font-medium text-fg-secondary">Tổng số dư</h2>
            <p className="mt-4 text-[26px] font-semibold leading-tight text-fg"><Money value={wallet.totalBalance} /></p>
            <p className="mt-3 text-caption leading-relaxed text-fg-secondary">Bao gồm số dư khả dụng và tiền đang chờ xử lý trong ví.</p>
          </Card>
        </div>
      </section>
      <p className="flex items-start gap-2 text-caption leading-relaxed text-fg-secondary">
        <Icon name="shield" size="sm" className="mt-0.5 shrink-0 text-primary" />
        <span>Thanh toán trực tiếp qua VNPAY không làm thay đổi số dư ví. <button type="button" onClick={() => changeTab('payments')} className="rounded font-medium text-primary underline underline-offset-2 focus-visible:ring-2 focus-visible:ring-ring">Xem thanh toán khóa học</button>.</span>
      </p>

      <Card as="section" variant="outlined" padding="none" className="rounded-2xl" aria-labelledby="wallet-history-title">
        <div className="p-5 pb-0 sm:p-6 sm:pb-0">
          <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
            <h2 id="wallet-history-title" className="text-headline-3 font-semibold text-fg">Lịch sử giao dịch</h2>
            {!historyLoading && !historyError && <span className="text-caption tabular-nums text-fg-secondary">{total} {['statement', 'payments'].includes(activeTab) ? 'giao dịch' : 'yêu cầu'}</span>}
          </div>
          <Tabs tabs={HISTORY_TABS} value={activeTab === 'payments' ? 'payments' : 'wallet'} onChange={key => changeTab(key === 'payments' ? 'payments' : 'statement')} />
          {activeTab !== 'payments' && <div className="mt-4"><Tabs tabs={TABS} value={activeTab} onChange={changeTab} /></div>}
          <p className="my-4 text-caption leading-relaxed text-fg-secondary">
            {activeTab === 'payments' ? 'Theo dõi các khoản thanh toán, học phí đang giữ, tiền đã chuyển cho gia sư và tiền hoàn của hợp đồng.'
              : activeTab === 'statement' ? 'Tất cả biến động số dư, gồm thanh toán bằng ví, hoàn tiền và điều chỉnh. Thanh toán trực tiếp qua VNPAY nằm trong tab Thanh toán khóa học.'
              : activeTab === 'topups' ? 'Theo dõi các yêu cầu nạp tiền. Số dư chỉ được cập nhật khi thanh toán được xác nhận.'
              : 'Theo dõi yêu cầu rút tiền và kết quả chuyển khoản về ngân hàng.'}
          </p>
        </div>
        <div aria-busy={historyLoading}>
          {!historyLoading && !historyError && balanceIssues.size > 0 && <p role="alert" className="mx-6 mb-4 rounded-xl border border-holding/30 bg-holding-subtle p-4 text-body-reg text-holding-strong">Lịch sử số dư có giao dịch chưa khớp để đối soát. Các dòng liên quan được đánh dấu “Chưa đối soát”; số dư được ghi nhận trong chi tiết cần được kiểm tra trước khi sử dụng.</p>}
          {(recordId || bookingId) && (
            <div role="status" className="mx-6 mb-4 flex flex-wrap items-center justify-between gap-2 rounded-xl border border-border bg-neutral-50 px-4 py-2.5 text-caption text-fg-secondary">
              <span>Đang lọc theo giao dịch được liên kết.</span>
              <Button variant="ghost" size="sm" onClick={clearTargetFilter}>Xem toàn bộ lịch sử</Button>
            </div>
          )}
          {!historyLoading && !historyError && (recordId || bookingId) && !items.some(matchesTarget) && <p role="status" className="px-6 pb-4 text-caption text-fg-secondary">Không tìm thấy giao dịch được liên kết trong danh sách của bạn.</p>}
          {historyLoading ? <div className="px-5 pb-6 sm:px-6"><TableSkeleton rows={4} /></div>
            : historyError ? (
              <div className="px-6 py-10 text-center">
                <p className="text-body-reg text-fg-secondary">Chưa tải được lịch sử giao dịch. Vui lòng thử lại.</p>
                <Button variant="outline" className="mt-4" onClick={() => historyQuery.refetch()}>Thử lại</Button>
              </div>
            ) : items.length === 0 ? (
              <div className="flex flex-col items-center px-6 py-12 text-center">
                <span className="mb-4 flex h-12 w-12 items-center justify-center rounded-xl bg-neutral-100 text-fg-secondary"><Icon name="history" size="md" /></span>
                <h3 className="font-semibold text-fg">{empty.title}</h3>
                <p className="mt-2 max-w-md text-body-reg leading-relaxed text-fg-secondary">{empty.description}</p>
              </div>
            ) : (
              <DataTable caption={activeTab === 'payments' ? 'Thanh toán khóa học' : activeTab === 'statement' ? "Lịch sử số dư ví học viên" : activeTab === 'topups' ? 'Yêu cầu nạp tiền' : 'Yêu cầu rút tiền'} columns={COLUMNS[activeTab]} minWidth={activeTab === 'payments' ? 900 : activeTab === 'statement' ? 650 : 740}>
                {activeTab === 'payments' ? items.map(item => <CoursePaymentHistoryRow key={item.id} payment={item} focused={matchesTarget(item)} />) : items.map(item => (
                  <tr id={`wallet-record-${item.id}`} key={item.id} className={matchesTarget(item) ? 'bg-brand-primary-50 ring-1 ring-inset ring-brand-primary-200' : 'transition-colors hover:bg-neutral-50'}>
                    {activeTab === 'statement' ? (
                      <>
                        <td className="px-4 py-4">
                          <p className="font-semibold text-fg">{walletTransactionLabel(item.type)}</p>
                          <details open={matchesTarget(item) || undefined} className="mt-2 text-fg-secondary">
                            <summary className="w-fit cursor-pointer rounded focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">Chi tiết giao dịch</summary>
                            <div className="mt-2 max-w-xs space-y-1 break-words">
                              {(item.description || item.reason) && <p>{item.description || item.reason}</p>}
                              <p>Số dư trước được ghi nhận: {item.balanceBefore != null ? <Money value={item.balanceBefore} /> : 'Chưa có thông tin'}</p>
                              {balanceIssues.has(item.id) && item.balanceAfter != null && <p>Số dư sau được ghi nhận: <Money value={item.balanceAfter} /></p>}
                              <p>Mã giao dịch: <span className="break-all">{item.id}</span></p>
                              {item.referenceId && <p>Mã tham chiếu: <span className="break-all">{item.referenceId}</span></p>}
                            </div>
                          </details>
                        </td>
                        <td className="whitespace-nowrap px-4 py-4 text-fg-secondary">{formatDateTime(item.createdAt)}</td>
                        <td className="whitespace-nowrap px-4 py-4 text-right"><SignedAmount amount={item.amount} direction={walletTransactionDirection(item)} /></td>
                        <td className="whitespace-nowrap px-4 py-4 text-right font-medium text-fg">
                          {balanceIssues.has(item.id) ? <span className="text-holding-strong">Chưa đối soát</span> : <Money value={item.balanceAfter} />}
                          <span className="mt-1 block text-[11px] font-normal text-fg-secondary">{walletTransactionBucketLabel(item)}</span>
                        </td>
                      </>
                    ) : (
                      <>
                        <td className="px-4 py-4">
                          {activeTab === 'topups' ? (
                            <div className="flex items-center gap-1">
                              <span className="break-all font-semibold text-fg">{item.transferReference || 'Chưa có mã'}</span>
                              {item.transferReference && <button type="button" onClick={() => copyReference(item.transferReference)} aria-label="Sao chép mã chuyển khoản" className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg text-fg-secondary hover:bg-neutral-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"><Icon name="content_copy" size="sm" /></button>}
                            </div>
                          ) : (
                            <><p className="font-semibold text-fg">{item.bankName}</p><p className="mt-1 text-fg-secondary">{item.accountNumber}</p><p className="text-fg-secondary">{item.accountHolderName}</p></>
                          )}
                        </td>
                        <td className="whitespace-nowrap px-4 py-4 text-fg-secondary">{formatDateTime(item.requestedAt)}</td>
                        <td className="whitespace-nowrap px-4 py-4 text-right font-semibold text-fg"><Money value={item.amount} /></td>
                        <td className="whitespace-nowrap px-4 py-4"><StateBadge status={item.status} domain={activeTab === 'topups' ? 'topup' : 'withdrawal'} /></td>
                        <td className="max-w-xs px-4 py-4 text-fg-secondary">
                          {item.rejectionReason || item.failureReason || item.adminNote || (activeTab === 'topups' && item.status === 'Pending' ? 'Chờ xác nhận thanh toán' : item.status === 'Pending' ? 'Chờ duyệt yêu cầu' : item.status === 'Processing' ? 'Đang xử lý chuyển khoản' : item.note || '—')}
                          {item.processedAt && <p className="mt-1">Cập nhật {formatDateTime(item.processedAt)}</p>}
                        </td>
                      </>
                    )}
                  </tr>
                ))}
              </DataTable>
            )}
        </div>
        {!historyLoading && !historyError && total > PAGE_SIZE && (
          <nav aria-label="Phân trang lịch sử giao dịch" className="flex flex-wrap items-center justify-between gap-3 border-t border-border p-5 sm:px-6">
            <p className="text-caption tabular-nums text-fg-secondary">Trang {history.pageNumber} / {history.totalPages}</p>
            <div className="flex gap-2">
              <Button variant="outline" size="sm" disabled={!history.hasPreviousPage} onClick={() => goToPage(page - 1)}>Trang trước</Button>
              <Button variant="outline" size="sm" disabled={!history.hasNextPage} onClick={() => goToPage(page + 1)}>Trang sau</Button>
            </div>
          </nav>
        )}
      </Card>
    </div>
  );
}
