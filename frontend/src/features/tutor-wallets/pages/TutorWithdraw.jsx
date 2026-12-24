import WithdrawalRecovery from '@/shared/components/common/WithdrawalRecovery';
import React, { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import walletService from '@/features/tutor-wallets/api/wallet.service';
import {
  invalidateTutorWallet,
  tutorWalletKeys,
  useTutorPayoutAccount,
  useTutorWallet,
} from '@/features/tutor-wallets/hooks/useTutorWallet';
import { useFinancialRequest } from '@/shared/hooks/useIdempotencyKey';
import { userFacingError } from '@/shared/utils/userFacingError';
import { formatCurrency, formatDateTime } from '@/shared/utils/formatters';
import { maskBankAccount, MIN_TUTOR_WITHDRAWAL, withdrawalBlocker } from '@/features/tutor-wallets/utils/tutorWallet';
import Money from '@/shared/components/ui/Money';
import PayoutAccountForm from '@/features/tutor-wallets/components/PayoutAccountForm';
import { useToast } from '@/shared/components/ui/Toast';
import { useConfirm } from '@/shared/components/ui/Dialog';
import ErrorState from '@/shared/components/common/ErrorState';
import { DetailSkeleton } from '@/shared/components/common/Skeleton';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Input, { Field } from '@/shared/components/ui/Input';
import StateBadge from '@/shared/components/common/StateBadge';
import WorkspacePageHeader from '@/shared/components/layout/WorkspacePageHeader';

export default function TutorWithdraw() {
  const toast = useToast();
  const confirm = useConfirm();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);

  const walletQuery = useTutorWallet(userId);
  const accountQuery = useTutorPayoutAccount(userId);
  const recentQuery = useQuery({
    queryKey: tutorWalletKeys.history(userId, 'withdrawals', 1, 5, null),
    queryFn: ({ signal }) => walletService.getWithdrawals({ pageNumber: 1, pageSize: 5, signal }),
    enabled: Boolean(userId),
    staleTime: 0,
    retry: false,
  });

  const wallet = walletQuery.data ?? null;
  const account = accountQuery.data ?? null;
  const withdrawals = recentQuery.data?.items || [];
  const loading = walletQuery.isPending || accountQuery.isPending;
  const loadError = walletQuery.error || accountQuery.error;

  const [amount, setAmount] = useState('50000');
  const [note, setNote] = useState('Rút thù lao giảng dạy');
  const [phase, setPhase] = useState(null);
  const [saveError, setSaveError] = useState('');
  const busy = useRef(false);
  const runFinancial = useFinancialRequest();
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  const retryFailed = () => {
    if (walletQuery.isError || !wallet) void walletQuery.refetch();
    if (accountQuery.isError) void accountQuery.refetch();
    if (recentQuery.isError) void recentQuery.refetch();
  };

  const available = wallet?.availableBalance || 0;
  const minWithdraw = wallet?.minWithdrawalAmount ?? MIN_TUTOR_WITHDRAWAL;
  const blocker = withdrawalBlocker(amount, available, account, minWithdraw);
  const submit = async event => {
    event.preventDefault();
    if (busy.current || blocker) return;
    const ownerId = userId;
    const value = Number(amount);
    const payload = { amount: value, bankName: account.bankName, bankCode: account.bankCode || undefined, accountNumber: account.accountNumber, accountHolderName: account.accountHolderName, note: note.trim() };
    busy.current = true; setPhase('confirming'); setSaveError('');
    try {
      const approved = await confirm({
        title: 'Xác nhận yêu cầu rút tiền', confirmText: 'Gửi yêu cầu', cancelText: 'Quay lại',
        content: <div className="space-y-3"><p className="text-2xl font-semibold text-fg"><Money value={value} /></p><dl className="space-y-2 text-body-reg"><div><dt className="text-fg-secondary">Ngân hàng nhận</dt><dd className="font-medium text-fg">{account.bankName}</dd></div><div><dt className="text-fg-secondary">Tài khoản</dt><dd className="font-medium text-fg">{maskBankAccount(account.accountNumber)} · {account.accountHolderName}</dd></div></dl><p className="leading-relaxed">Sau khi gửi, số tiền này được tạm giữ khỏi số dư có thể rút để chờ xử lý. Bạn có thể theo dõi yêu cầu trong lịch sử ví.</p></div>,
      });
      if (!approved || !mounted.current) return;
      setPhase('sending');
      const created = await runFinancial('tutor-withdraw', payload,
        key => walletService.createWithdrawal(payload, key),
        '/wallets/me/withdrawals');
      await invalidateTutorWallet(queryClient, ownerId);
      if (!mounted.current) return;
      toast.success('Đã gửi yêu cầu rút tiền. Bạn có thể theo dõi trạng thái trong lịch sử ví.');
      navigate(created?.id ? `/tutor/wallet?recordId=${created.id}` : '/tutor/wallet');
    } catch (err) {
      if (!mounted.current) return;
      setSaveError(userFacingError(err, err?.status === 400 || err?.status === 409
        ? 'Chưa gửi được yêu cầu. Vui lòng kiểm tra lại số dư và thông tin ngân hàng.'
        : 'Chưa xác nhận được yêu cầu rút tiền. Kiểm tra lịch sử ví hoặc thử lại.'));
      if (err?.status === 400 || err?.status === 409) {
        void walletQuery.refetch();
      }
    } finally { busy.current = false; if (mounted.current) setPhase(null); }
  };

  if (loading) return <div className="mx-auto max-w-4xl" role="status" aria-label="Đang tải thông tin rút tiền"><DetailSkeleton /></div>;
  if (!wallet || (accountQuery.isError && accountQuery.data === undefined)) {
    return <ErrorState error={loadError} title="Chưa tải được thông tin rút tiền" onRetry={retryFailed} backPath="/tutor/wallet" backLabel="Về ví gia sư" />;
  }
  return <div className="mx-auto max-w-5xl space-y-6">
    <Button as={Link} to="/tutor/wallet" variant="ghost" disabled={Boolean(phase)} icon={<Icon name="arrow_back" size="sm" />}>Về ví gia sư</Button>
    <WorkspacePageHeader title="Rút tiền về ngân hàng" description="Kiểm tra số tiền và tài khoản nhận trước khi gửi yêu cầu." />
    <WithdrawalRecovery operation="tutor-withdraw" disabled={Boolean(phase)} />
    <div className="grid items-start gap-6 lg:grid-cols-[minmax(0,1.7fr)_minmax(240px,1fr)]">
      <Card padding="lg" variant="outlined" className="space-y-5 rounded-2xl">
        <div className="rounded-xl border border-success/20 bg-success-subtle p-4">
          <div className="flex items-center justify-between gap-2">
            <p className="text-body-reg text-success-strong">Số dư có thể rút</p>
            {walletQuery.isFetching && !walletQuery.isPending && <span role="status" className="text-[11px] font-medium text-fg-secondary">Đang cập nhật…</span>}
          </div>
          <p className="mt-2 text-[28px] font-semibold text-success-strong"><Money value={available} /></p>
        </div>
        <form onSubmit={submit} className="space-y-5">
          <fieldset disabled={Boolean(phase)} className="min-w-0 space-y-5">
            <Field label="Số tiền muốn rút (₫)" htmlFor="withdraw-amount" required hint={`Từ ${formatCurrency(minWithdraw)} đến ${formatCurrency(available)}`}>
              <Input id="withdraw-amount" type="number" inputMode="decimal" min={minWithdraw} max={available} step="0.01" required value={amount} onChange={event => { setAmount(event.target.value); setSaveError(''); }} aria-invalid={!Number.isFinite(Number(amount)) || Number(amount) < minWithdraw || Number(amount) > available} aria-describedby={blocker ? 'withdraw-blocker' : undefined} className="text-lg font-semibold tabular-nums" />
              <Button variant="ghost" size="sm" className="mt-2 px-0 text-primary" disabled={available < minWithdraw} onClick={() => { setAmount(String(available)); setSaveError(''); }}>Rút toàn bộ</Button>
            </Field>
            <section aria-labelledby="payout-account-title" className="space-y-2"><h2 id="payout-account-title" className="text-body-reg font-medium text-fg">Ngân hàng nhận tiền</h2><PayoutAccountForm account={account} onSaved={next => { if (userId) queryClient.setQueryData(tutorWalletKeys.payoutAccount(userId), next); setSaveError(''); }} disabled={Boolean(phase)} /></section>
            <Field label="Ghi chú" htmlFor="withdraw-note"><Input id="withdraw-note" value={note} maxLength={500} onChange={event => { setNote(event.target.value); setSaveError(''); }} /></Field>
          </fieldset>
          {blocker && <p id="withdraw-blocker" role="status" className="text-body-reg text-danger-strong">{blocker}</p>}
          {saveError && <div role="alert" className="space-y-2 rounded-xl bg-danger-subtle p-4 text-body-reg text-danger-strong"><p>{saveError}</p><Link to="/tutor/wallet" className="inline-flex min-h-11 items-center font-medium underline">Kiểm tra lịch sử ví</Link></div>}
          <Button type="submit" fullWidth disabled={Boolean(blocker || phase)} loading={phase === 'sending'} icon={<Icon name="arrow_forward" size="sm" />}>{phase === 'sending' ? 'Đang gửi yêu cầu…' : 'Kiểm tra yêu cầu rút'}</Button>
          <p className="text-caption leading-relaxed text-fg-secondary">Gửi yêu cầu chưa đồng nghĩa với tiền đã về ngân hàng. Trạng thái Hoàn tất sẽ hiển thị khi yêu cầu đã được xử lý thành công.</p>
        </form>
      </Card>
      <Card padding="lg" variant="outlined" className="space-y-4 rounded-2xl"><h2 className="text-headline-3 font-semibold text-fg">Yêu cầu gần đây</h2>
        {recentQuery.isPending ? <p role="status" className="py-3 text-body-reg text-fg-secondary">Đang tải yêu cầu gần đây…</p>
          : recentQuery.isError && !recentQuery.data ? <div className="space-y-3 py-3"><p className="text-body-reg text-fg-secondary">Chưa tải được yêu cầu gần đây.</p><Button type="button" variant="outline" size="sm" onClick={() => recentQuery.refetch()}>Thử lại</Button></div>
          : withdrawals.length ? <ul className="divide-y divide-border">{withdrawals.map(item => <li key={item.id} className="space-y-2 py-3"><StateBadge status={item.status} domain="withdrawal" /><p className="text-lg font-semibold text-fg"><Money value={item.amount} /></p><p className="text-caption text-fg-secondary">{formatDateTime(item.requestedAt)}</p><Link to={`/tutor/wallet?recordId=${item.id}`} className="inline-flex min-h-11 items-center text-caption font-medium text-primary">Xem yêu cầu</Link></li>)}</ul> : <p className="py-3 text-body-reg text-fg-secondary">Chưa có yêu cầu rút tiền.</p>}
      </Card>
    </div>
  </div>;
}
