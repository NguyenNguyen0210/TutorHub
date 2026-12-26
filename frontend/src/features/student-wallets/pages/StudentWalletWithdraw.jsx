import WithdrawalRecovery from '@/shared/components/common/WithdrawalRecovery';
import { userFacingError } from '@/shared/utils/userFacingError';
import React, { useState, useEffect, useRef } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useFinancialRequest } from '@/shared/hooks/useIdempotencyKey';
import { Link, useNavigate } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import studentWalletService from '@/features/student-wallets/api/studentWallet.service';
import { invalidateStudentWallet, useStudentWallet } from '@/features/student-wallets/hooks/useStudentWallet';
import { formatCurrency, formatDateTime } from '@/shared/utils/formatters';
import { DetailSkeleton } from '@/shared/components/common/Skeleton';
import ErrorState from '@/shared/components/common/ErrorState';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Input, { Select, Field } from '@/shared/components/ui/Input';
import { useToast } from '@/shared/components/ui/Toast';
import { useConfirm } from '@/shared/components/ui/Dialog';
import Money from '@/shared/components/ui/Money';
import StateBadge from '@/shared/components/common/StateBadge';
import Callout from '@/shared/components/ui/Callout';
import { VIETNAM_BANKS } from '@/shared/config/vietnamBanks';
import { validateWithdrawal } from '@/features/student-wallets/utils/walletAmounts';

const MIN_WITHDRAW = 50000;

export default function StudentWalletWithdraw() {
  const toast = useToast();
  const confirm = useConfirm();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);
  const runFinancial = useFinancialRequest();

  const walletQuery = useStudentWallet(userId);
  const wallet = walletQuery.data ?? null;
  const loading = walletQuery.isPending;
  const error = walletQuery.error;

  const [withdrawAmount, setWithdrawAmount] = useState('100000');
  const [selectedBank, setSelectedBank] = useState('VCB');
  const [accountNumber, setAccountNumber] = useState('');
  const [accountHolderName, setAccountHolderName] = useState('');
  const [withdrawNote, setWithdrawNote] = useState("Rút tiền từ Ví học viên");
  const [submitting, setSubmitting] = useState(false);
  const submittingRef = useRef(false);
  const [withdrawalResult, setWithdrawalResult] = useState(null);
  const [amountTouched, setAmountTouched] = useState(false);
  const [submissionError, setSubmissionError] = useState(null);

  useEffect(() => {
    document.title = 'Rút tiền ví';
  }, []);

  const available = wallet?.availableBalance ?? 0;
  const minWithdraw = wallet?.minWithdrawalAmount ?? MIN_WITHDRAW;
  const { amount, error: amountError } = validateWithdrawal(withdrawAmount, minWithdraw, available);
  const blocker = amountError || (!accountNumber.trim() || !accountHolderName.trim()
    ? 'Vui lòng nhập đầy đủ số tài khoản và tên chủ tài khoản.' : null);

  const handleRequestWithdrawal = async (e) => {
    e.preventDefault();
    if (submittingRef.current || submitting || withdrawalResult) return;
    if (blocker) {
      toast.error(blocker);
      return;
    }

    const bankObj = VIETNAM_BANKS.find((b) => b.code === selectedBank) || VIETNAM_BANKS[0];

    submittingRef.current = true;
    try {
      const confirmed = await confirm({
        title: 'Xác nhận yêu cầu rút tiền',
        content: <div className="space-y-3 text-body-reg text-fg-secondary">
          <p>Số tiền: <strong className="text-fg"><Money value={amount} /></strong></p>
          <p>Ngân hàng: <strong className="text-fg">{bankObj.name}</strong></p>
          <p>Số tài khoản: <strong className="break-all text-fg">{accountNumber.trim()}</strong></p>
          <p>Chủ tài khoản: <strong className="break-words text-fg">{accountHolderName.trim().toUpperCase()}</strong></p>
          <p className="text-caption">Số tiền được tạm giữ trong thời gian xét duyệt và chuyển khoản.</p>
        </div>,
        confirmText: 'Gửi yêu cầu',
        cancelText: 'Kiểm tra lại',
      });
      if (!confirmed) return;

      const ownerId = userId;
      setSubmitting(true);
      setSubmissionError(null);
      const payload = {
        amount,
        bankName: bankObj.name,
        bankCode: bankObj.code,
        accountNumber: accountNumber.trim(),
        accountHolderName: accountHolderName.trim().toUpperCase(),
        note: withdrawNote.trim() || 'Rút tiền từ Ví Học Viên',
      };
      const result = await runFinancial('student-withdraw', payload,
        key => studentWalletService.requestWithdrawal(payload, key),
        '/wallets/me/withdrawals');
      await invalidateStudentWallet(queryClient, ownerId);
      if (result.recovered) navigate(`/student/wallet?tab=withdrawals&recordId=${result.id}`);
      else setWithdrawalResult(result);
    } catch (err) {
      setSubmissionError(userFacingError(err, 'Không thể gửi yêu cầu rút tiền. Vui lòng kiểm tra thông tin và thử lại.'));
    } finally {
      submittingRef.current = false;
      setSubmitting(false);
    }
  };

  if (loading) {
    return (
      <div className="max-w-2xl mx-auto">
        <DetailSkeleton />
      </div>
    );
  }

  if (!wallet) {
    return (
      <div className="py-12">
        <ErrorState
          error={error}
          title="Không thể tải Ví học viên"
          onRetry={() => walletQuery.refetch()}
        />
      </div>
    );
  }

  return (
    <div className="max-w-2xl mx-auto space-y-5">
      <nav aria-label="Đường dẫn trang">
        <Link
          to="/student/wallet"
          className="inline-flex items-center gap-1.5 text-caption font-semibold text-fg-secondary hover:text-brand-primary-700 transition-colors"
        >
          <Icon name="arrow_back" size="sm" />
          Quay lại Ví học viên
        </Link>
      </nav>

      <div>
        <h1 className="text-headline-page text-fg tracking-tight">
          Rút tiền về ngân hàng
        </h1>
        <p className="text-body-reg text-fg-secondary mt-1">
          Chuyển tiền từ số dư khả dụng về tài khoản ngân hàng của bạn.
        </p>
      </div>

      <WithdrawalRecovery operation="student-withdraw" disabled={submitting} />
      {withdrawalResult ? (
        <Card padding="lg" variant="outlined" className="space-y-5 rounded-2xl">
          <div className="flex items-start gap-3">
            <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-brand-primary-50 text-primary"><Icon name="schedule" size="md" /></span>
            <div><h2 className="text-headline-3 font-semibold text-fg">Đã gửi yêu cầu rút tiền</h2><p className="mt-2 text-body-reg text-fg-secondary">Theo dõi trạng thái xét duyệt và chuyển khoản trong lịch sử rút tiền.</p></div>
          </div>
          <dl className="divide-y divide-border text-body-reg">
            <div className="flex flex-wrap justify-between gap-2 py-3"><dt className="text-fg-secondary">Số tiền</dt><dd className="font-semibold text-fg"><Money value={withdrawalResult.amount} /></dd></div>
            <div className="flex flex-wrap justify-between gap-2 py-3"><dt className="text-fg-secondary">Trạng thái</dt><dd><StateBadge domain="withdrawal" status={withdrawalResult.status} /></dd></div>
            <div className="flex flex-wrap justify-between gap-2 py-3"><dt className="text-fg-secondary">Tài khoản nhận</dt><dd className="text-fg">{withdrawalResult.bankName} · {withdrawalResult.accountNumber}</dd></div>
            <div className="flex flex-wrap justify-between gap-2 py-3"><dt className="text-fg-secondary">Chủ tài khoản</dt><dd className="break-words text-fg">{withdrawalResult.accountHolderName}</dd></div>
            {withdrawalResult.requestedAt && <div className="flex flex-wrap justify-between gap-2 py-3"><dt className="text-fg-secondary">Thời gian gửi</dt><dd className="text-fg">{formatDateTime(withdrawalResult.requestedAt)}</dd></div>}
            {withdrawalResult.id && <div className="space-y-1 py-3"><dt className="text-fg-secondary">Mã yêu cầu</dt><dd className="break-all text-caption text-fg">{withdrawalResult.id}</dd></div>}
          </dl>
          <Button as={Link} to="/student/wallet" fullWidth>Quay lại ví học viên</Button>
        </Card>
      ) : <form onSubmit={handleRequestWithdrawal}>
        <Card padding="lg" variant="outlined" className="space-y-5 rounded-2xl">
          <div className="p-3.5 rounded-brand-md bg-neutral-50 border border-border flex justify-between items-center gap-3">
            <span className="text-caption text-fg-secondary">
              Số dư khả dụng:{walletQuery.isFetching && !walletQuery.isPending ? ' (đang cập nhật…)' : ''}
            </span>
            <span className="text-body-reg font-bold text-fg tabular-nums">
              {formatCurrency(available)}
            </span>
          </div>

          <Field label="Số tiền muốn rút" htmlFor="withdraw-amount" required hint={`Tối thiểu ${formatCurrency(minWithdraw)}. Nhập tối đa 2 chữ số thập phân.`}
            error={amountTouched ? amountError : undefined}>
            <Input
              id="withdraw-amount"
              type="text"
              inputMode="decimal"
              value={withdrawAmount}
              onChange={(e) => { setWithdrawAmount(e.target.value); setAmountTouched(true); }}
              onBlur={() => setAmountTouched(true)}
              state={amountTouched && amountError ? 'error' : 'default'}
              aria-invalid={amountTouched && Boolean(amountError) || undefined}
              required
            />
          </Field>

          <Field label="Ngân hàng nhận tiền" htmlFor="withdraw-bank" required>
            <Select
              id="withdraw-bank"
              value={selectedBank}
              onChange={(e) => setSelectedBank(e.target.value)}
            >
              {VIETNAM_BANKS.map((b) => (
                <option key={b.code} value={b.code}>
                  {b.name} ({b.code})
                </option>
              ))}
            </Select>
          </Field>

          <Field label="Số tài khoản ngân hàng" htmlFor="withdraw-account-number" required>
            <Input
              id="withdraw-account-number"
              inputMode="numeric"
              placeholder="Ví dụ: 0123456789"
              value={accountNumber}
              onChange={(e) => setAccountNumber(e.target.value)}
              required
            />
          </Field>

          <Field
            label="Tên chủ tài khoản (In hoa không dấu)"
            htmlFor="withdraw-account-holder"
            required
          >
            <Input
              id="withdraw-account-holder"
              placeholder="Ví dụ: NGUYEN VAN A"
              value={accountHolderName}
              onChange={(e) => setAccountHolderName(e.target.value.toUpperCase())}
              required
            />
          </Field>

          <Field label="Ghi chú (Tùy chọn)" htmlFor="withdraw-note">
            <Input
              id="withdraw-note"
              value={withdrawNote}
              onChange={(e) => setWithdrawNote(e.target.value)}
            />
          </Field>

          <p className="text-[12px] text-fg-secondary leading-relaxed m-0 p-3 rounded-brand-md bg-holding-subtle border border-holding/30 text-holding-strong">
            Số tiền rút được tạm giữ trong thời gian xét duyệt và chuyển khoản. Nếu yêu cầu thất bại, tiền được hoàn vào số dư khả dụng.
          </p>

          {submissionError && <Callout variant="danger" icon={<Icon name="report_problem" size="sm" />}>{submissionError}</Callout>}

          <div className="flex flex-col sm:flex-row sm:items-center sm:justify-end gap-2.5 pt-2 border-t border-border">
            <Button as={Link} to="/student/wallet" variant="outline" size="md" disabled={submitting}>
              Hủy bỏ
            </Button>
            <Button
              type="submit"
              variant="primary"
              size="md"
              loading={submitting}
              disabled={Boolean(blocker)}
              icon={!submitting && <Icon name="payments" size="sm" />}
            >
              {submitting ? 'Đang gửi yêu cầu…' : 'Gửi yêu cầu rút tiền'}
            </Button>
          </div>
        </Card>
      </form>}
    </div>
  );
}
