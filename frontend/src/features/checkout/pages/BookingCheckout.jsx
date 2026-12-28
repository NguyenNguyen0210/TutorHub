import { requirePaymentRedirect } from '@/shared/api/financialRecovery';
import { userFacingError } from '@/shared/utils/userFacingError';
import React, { useState, useEffect, useCallback, useRef } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useFinancialRequest } from '@/shared/hooks/useIdempotencyKey';
import { useParams, useNavigate, Link } from 'react-router-dom';
import { cn } from '@/shared/lib/cn';
import { useAuthStore } from '@/features/auth/store/authStore';
import paymentService from '@/features/payments/api/payment.service';
import studentWalletService from '@/features/student-wallets/api/studentWallet.service';
import { studentWalletKeys, useStudentWallet } from '@/features/student-wallets/hooks/useStudentWallet';
import bookingService from '@/features/bookings/api/booking.service';
import { bookingKeys, invalidateAfterBookingPaid } from '@/features/bookings/utils/bookingQueries';
import tutorService from '@/features/tutors/api/tutor.service';
import CheckoutTopUpDialog from '@/features/checkout/components/CheckoutTopUpDialog';
import { hasBookingExpired, walletFunding } from '@/features/checkout/utils/checkout';
import CountdownTimer from '@/shared/components/feedback/CountdownTimer';
import { formatCurrency } from '@/shared/utils/formatters';
import Money from '@/shared/components/ui/Money';
import { useToast } from '@/shared/components/ui/Toast';
import { DetailSkeleton } from '@/shared/components/common/Skeleton';
import ErrorState from '@/shared/components/common/ErrorState';
import Card, { CardHeader } from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Callout from '@/shared/components/ui/Callout';
import Icon from '@/shared/components/ui/Icon';
import Avatar from '@/shared/components/ui/Avatar';

export default function BookingCheckout() {
  const toast = useToast();
  const { id } = useParams();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);
  const runFinancial = useFinancialRequest();

  const [selectedMethod, setSelectedMethod] = useState('vnpay');
  const [paymentError, setPaymentError] = useState(null);
  const [isExpired, setIsExpired] = useState(false);
  const [topUpOpen, setTopUpOpen] = useState(false);
  const handledPaidRef = useRef(false);
  const paymentLockRef = useRef(false);

  const bookingQuery = useQuery({
    queryKey: bookingKeys.detail(userId, id),
    queryFn: ({ signal }) => bookingService.getBookingById(id, { signal }),
    enabled: Boolean(userId && id),
    refetchInterval: (query) => {
      const data = query.state.data;
      return data?.status === 'Holding' && !hasBookingExpired(data) ? 5000 : false;
    },
    refetchIntervalInBackground: false,
    refetchOnWindowFocus: 'always',
  });

  const walletQuery = useStudentWallet(userId);

  const booking = bookingQuery.data ?? null;
  const wallet = walletQuery.data ?? null;
  const loadingWallet = walletQuery.isFetching;
  const loadingBooking = Boolean(id) && bookingQuery.isPending;
  const bookingError = !id ? new Error('Thiếu mã đơn đặt chỗ trong đường dẫn.') : bookingQuery.error;

  const serviceQuery = useQuery({
    queryKey: bookingKeys.service(booking?.serviceId),
    queryFn: ({ signal }) => tutorService.getServiceById(booking.serviceId, { signal }),
    enabled: Boolean(booking?.serviceId),
    retry: false,
  });
  const service = serviceQuery.data ?? null;

  const loadWallet = useCallback(async () => {
    const result = await walletQuery.refetch();
    if (userId) {
      void queryClient.invalidateQueries({ queryKey: studentWalletKeys.historyAll(userId) });
    }
    return result.data ?? null;
  }, [queryClient, userId, walletQuery]);

  useEffect(() => {
    handledPaidRef.current = false;
    setIsExpired(false);
  }, [id]);

  useEffect(() => {
    if (!booking) return;
    if (booking.status === 'Paid') {
      if (!handledPaidRef.current) {
        handledPaidRef.current = true;
        toast.info('Đơn hàng này đã được thanh toán thành công.');
        navigate('/student/dashboard');
      }
      return;
    }
    if (booking.status === 'Cancelled' || booking.status === 'Expired' || hasBookingExpired(booking)) {
      setIsExpired(true);
    }
  }, [booking, navigate, toast]);

  const walletPayMutation = useMutation({
    mutationFn: ({ bookingId, key }) => studentWalletService.payBookingFromWallet(bookingId, key),
    networkMode: 'always',
    retry: false,
  });

  const vnpayMutation = useMutation({
    mutationFn: ({ bookingId, key }) => paymentService.createVnPayUrl(bookingId, key),
    networkMode: 'always',
    retry: false,
  });

  const loading = walletPayMutation.isPending || vnpayMutation.isPending;

  if (loadingBooking) {
    return (
      <div className="max-w-4xl mx-auto px-4 py-12 space-y-6">
        <DetailSkeleton />
      </div>
    );
  }

  if (bookingError || !booking) {
    return (
      <div className="max-w-4xl mx-auto px-4 py-12">
        <ErrorState
          error={bookingError || new Error('Không tìm thấy đơn đặt chỗ.')}
          title="Không thể tải đơn thanh toán"
          onRetry={() => bookingQuery.refetch()}
          backPath="/"
          backLabel="Quay lại danh sách gia sư"
        />
      </div>
    );
  }

  const totalPrice = Number(booking.totalPrice || 0);
  const totalSessions = Number(booking.totalSessions || 1);
  const pricePerSession = totalSessions > 0 ? Math.round(totalPrice / totalSessions) : totalPrice;

  const hasEnoughWalletBalance = (wallet?.availableBalance || 0) >= totalPrice;
  const { shortfall, suggestedTopUp } = walletFunding(totalPrice, wallet?.availableBalance ?? 0);
  const servicePath = booking.serviceId ? `/services/${booking.serviceId}` : '/';
  const serviceTitle = booking.serviceTitle || service?.title || booking.subjectName || 'Gói học';
  const paymentDisabled = isExpired || hasBookingExpired(booking);

  const refreshTopUpBalance = async () => {
    const updated = await loadWallet();
    if (!updated) {
      toast.error('Chưa thể tải số dư ví. Vui lòng thử lại.');
      return false;
    }
    if (updated.availableBalance >= totalPrice) {
      if (isExpired || hasBookingExpired(booking)) {
        setIsExpired(true);
        toast.info('Số dư đã cập nhật, nhưng đơn giữ chỗ đã hết hạn. Vui lòng tạo đơn mới để thanh toán.');
        return true;
      }
      setSelectedMethod('wallet');
      toast.success('Số dư đã cập nhật. Bạn có thể thanh toán bằng ví.');
      return true;
    }
    toast.info('Ví chưa đủ số dư. Nếu vừa nạp tiền, vui lòng chờ xác nhận rồi cập nhật lại.');
    return false;
  };

  const handlePayWallet = async () => {
    if (paymentLockRef.current || loading) return;
    if (isExpired || hasBookingExpired(booking)) {
      setIsExpired(true);
      toast.error('Đơn giữ chỗ đã hết hạn. Vui lòng tạo lại đơn hàng mới.');
      return;
    }
    if (!hasEnoughWalletBalance) {
      toast.error("Số dư Ví học viên không đủ để thanh toán toàn bộ khóa học.");
      return;
    }
    const ownerId = userId;
    paymentLockRef.current = true;
    try {
      setPaymentError(null);

      await runFinancial(`booking:${booking.id}`, 'wallet',
        key => walletPayMutation.mutateAsync({ bookingId: booking.id, key }), `/payments/${booking.id}/wallet`);
      handledPaidRef.current = true;
      await invalidateAfterBookingPaid(queryClient, ownerId, booking.id, { includeWalletBalance: true });
      toast.success("Thanh toán thành công từ Ví học viên! Hợp đồng đã được kích hoạt.");
      navigate('/student/dashboard');
    } catch (err) {
      setPaymentError(userFacingError(err, "Không thể thanh toán từ Ví học viên."));
    } finally {
      paymentLockRef.current = false;
    }
  };

  const handlePayVNPay = async () => {
    if (paymentLockRef.current || loading) return;
    if (isExpired || hasBookingExpired(booking)) {
      setIsExpired(true);
      toast.error('Đơn giữ chỗ đã hết hạn. Vui lòng tạo lại đơn hàng mới.');
      return;
    }
    paymentLockRef.current = true;
    try {
      setPaymentError(null);

      const redirect = await runFinancial(`booking:${booking.id}`, 'vnpay',
        key => vnpayMutation.mutateAsync({ bookingId: booking.id, key }).then(requirePaymentRedirect), '/payments/vnpay/create-url');
      window.location.href = redirect.paymentUrl;
    } catch (err) {
      setPaymentError(userFacingError(err, "Không tạo được đường dẫn thanh toán VNPAY."));
    } finally {
      paymentLockRef.current = false;
    }
  };

  return (
    <div className="w-full max-w-6xl mx-auto px-4 sm:px-6 py-4 sm:py-8 space-y-4 sm:space-y-5">
      {/* Compact mobile checkout header + desktop 3-step stepper */}
      <div className="flex items-center justify-between gap-2 sm:hidden">
        <p className="text-headline-2 font-bold text-fg">Thanh toán</p>
        <span className="rounded-pill bg-brand-primary-50 px-2.5 py-1 text-caption font-semibold text-brand-primary-700">
          Bước 2 / 3
        </span>
      </div>
      <div className="hidden sm:flex items-center justify-between px-6 py-3 rounded-brand-lg bg-surface border border-border text-caption">
        <div className="flex items-center gap-2 text-success-strong font-semibold">
          <span className="w-6 h-6 rounded-full bg-success-subtle text-success-strong flex items-center justify-center">
            <Icon name="check" size="xs" />
          </span>
          <span>1. Chọn gói học</span>
        </div>
        <div className="w-16 h-0.5 bg-brand-primary-200" />
        <div className="flex items-center gap-2 text-brand-primary-700 font-bold">
          <span className="w-6 h-6 rounded-full bg-brand-primary-600 text-white flex items-center justify-center text-[11px] font-bold">
            2
          </span>
          <span>Khóa giữ chỗ &amp; Thanh toán</span>
        </div>
        <div className="w-16 h-0.5 bg-neutral-200" />
        <div className="flex items-center gap-2 text-fg-secondary font-medium">
          <span className="w-6 h-6 rounded-full bg-neutral-100 text-fg-secondary flex items-center justify-center text-[11px] font-bold">
            3
          </span>
          <span>Kích hoạt hợp đồng</span>
        </div>
      </div>

      {/* 15-Minute Hold Countdown Timer (distinct from post-session escrow release) */}
      <CountdownTimer
        expiresAt={booking.holdingExpiresAt}
        expired={isExpired}
        onExpire={() => setIsExpired(true)}
        onReorderPath={servicePath}
      />

      {/* Main 2-Column Grid */}
      <div className="grid grid-cols-1 lg:grid-cols-[minmax(0,6.5fr)_minmax(0,5.5fr)] gap-4 sm:gap-6 items-start">
        {/* Left Column: Compact Order Summary */}
        <div className="min-w-0 space-y-4">
          <Card padding="none" className="border border-border shadow-brand-sm p-4 sm:p-6 space-y-3 sm:space-y-4">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="font-mono text-[12px] font-bold text-brand-primary-700 bg-brand-primary-50 px-2 py-0.5 rounded border border-brand-primary-200">
                Đơn #{String(booking.id).slice(0, 8)}
              </span>
              <span className="text-caption font-medium text-fg-secondary">
                {totalSessions} buổi × {booking.sessionDurationMinutes || 60} phút
              </span>
            </div>

            <div className="space-y-2">
              <h1 className="text-[18px] sm:text-headline-2 font-bold leading-snug text-fg">
                {booking.serviceId ? (
                  <Link
                    to={servicePath}
                    className="hover:text-brand-primary-700 hover:underline underline-offset-4"
                  >
                    {serviceTitle}
                  </Link>
                ) : serviceTitle}
              </h1>
              <div className="flex min-w-0 items-center gap-2 text-caption sm:text-body-reg text-fg-secondary">
                <Avatar src={booking.tutorAvatarUrl || service?.tutor?.avatarUrl || service?.tutorAvatarUrl} name={booking.tutorName} size="sm" />
                <span className="min-w-0 break-words">
                  Gia sư: <span className="font-medium text-fg">{booking.tutorName || 'Gia sư chuyên môn'}</span>
                </span>
              </div>
            </div>

            {/* Financial breakdown — flat, scannable, total emphasized over average */}
            <dl className="space-y-2 border-t border-border pt-3 text-caption text-fg-secondary">
              <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
                <dt>Quy đổi trung bình:</dt>
                <dd className="font-semibold text-fg tabular-nums">
                  ≈ <Money value={pricePerSession} /> / buổi
                </dd>
              </div>
              <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1 text-success-strong">
                <dt className="flex items-center gap-1">
                  <Icon name="check" size="xs" />
                  <span>Phí dịch vụ nền tảng:</span>
                </dt>
                <dd className="font-semibold">0 ₫ (Miễn phí cho học viên)</dd>
              </div>
              <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1 border-t border-border pt-3 text-body-reg font-bold text-fg">
                <dt>Tổng thanh toán</dt>
                <dd className="text-[24px] sm:text-headline-1 text-success-strong font-bold leading-tight">
                  <Money value={totalPrice} className="whitespace-nowrap" />
                </dd>
              </div>
            </dl>
          </Card>

          <div className="hidden lg:block text-left">
            <Link
              to={servicePath}
              className="text-caption text-fg-secondary hover:text-brand-primary-700 font-semibold inline-flex items-center gap-1 transition-colors"
            >
              <Icon name="arrow_back" size="xs" />
              Chọn gia sư hoặc khóa học khác
            </Link>
          </div>
        </div>

        {/* Right Column: Payment Method Selector, Escrow Terms & Primary CTA */}
        <div className="min-w-0 space-y-4">
          <Card padding="none" className="space-y-4 border border-border shadow-brand-sm p-4 sm:p-6">
            <CardHeader
              title="Phương thức thanh toán"
              className="mb-0"
              icon={<Icon name="credit_card" size="sm" className="text-brand-primary-600" />}
            />

            {paymentError && <Callout variant="danger">{paymentError}</Callout>}

            <fieldset className="min-w-0 space-y-2.5 sm:space-y-3">
              <legend className="sr-only">Chọn phương thức thanh toán</legend>
              <div className={cn(
                'rounded-brand-md border-2 p-3 sm:p-3.5 transition-colors',
                selectedMethod === 'wallet' ? 'border-success-strong bg-success-subtle/40' : 'border-border'
              )}>
                <label className="flex cursor-pointer items-start gap-3" htmlFor="checkout-wallet">
                  <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-brand-md bg-success-strong text-white">
                    <Icon name="account_balance_wallet" size="sm" />
                  </span>
                  <span className="min-w-0 flex-1 space-y-0.5">
                    <span className="block text-body-reg font-bold text-fg">Ví học viên</span>
                    <span className="block text-caption text-fg-secondary">
                      {loadingWallet ? 'Đang tải số dư…' : wallet ? <>Số dư: <Money value={wallet.availableBalance} className="whitespace-nowrap font-semibold text-fg" /></> : 'Chưa tải được số dư ví'}
                    </span>
                    {wallet && hasEnoughWalletBalance && <span className="block text-caption text-fg-secondary">Đủ số dư thanh toán toàn bộ gói học.</span>}
                  </span>
                  <input
                    id="checkout-wallet"
                    type="radio"
                    name="checkout-payment"
                    value="wallet"
                    checked={selectedMethod === 'wallet'}
                    onChange={() => setSelectedMethod('wallet')}
                    disabled={paymentDisabled || loading || loadingWallet || !wallet}
                    className="mt-1 h-5 w-5 shrink-0 accent-success-strong"
                  />
                </label>
                {wallet && !hasEnoughWalletBalance && (
                  <button
                    type="button"
                    disabled={paymentDisabled || loading || loadingWallet}
                    onClick={() => setTopUpOpen(true)}
                    className="ml-[52px] inline-flex min-h-11 flex-wrap items-center gap-1 text-left text-caption font-semibold text-brand-primary-700 underline underline-offset-4 disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    Thiếu <Money value={shortfall} className="whitespace-nowrap" /> · Nạp thêm <Money value={suggestedTopUp} className="whitespace-nowrap" /> <Icon name="arrow_forward" size="xs" />
                  </button>
                )}
                {!wallet && !loadingWallet && (
                  <button type="button" onClick={loadWallet} className="ml-[52px] min-h-11 text-caption font-semibold text-brand-primary-700 underline">Thử tải lại số dư</button>
                )}
              </div>

              <label htmlFor="checkout-vnpay" className={cn(
                'flex cursor-pointer items-start gap-3 rounded-brand-md border-2 p-3 sm:p-3.5 transition-colors',
                selectedMethod === 'vnpay' ? 'border-brand-primary-600 bg-brand-primary-50/40' : 'border-border'
              )}>
                <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-brand-md bg-brand-primary-600 text-[9px] font-extrabold text-white">VNPAY</span>
                <span className="min-w-0 flex-1 space-y-0.5">
                  <span className="block text-body-reg font-bold text-fg">VNPAY</span>
                  <span className="block text-caption leading-relaxed text-fg-secondary">ATM nội địa, VNPAY-QR, Visa/Mastercard</span>
                </span>
                <input
                  id="checkout-vnpay"
                  type="radio"
                  name="checkout-payment"
                  value="vnpay"
                  checked={selectedMethod === 'vnpay'}
                  onChange={() => setSelectedMethod('vnpay')}
                  disabled={paymentDisabled || loading}
                  className="mt-1 h-5 w-5 shrink-0 accent-brand-primary-600"
                />
              </label>
            </fieldset>

            {/* Escrow release terms placed directly above the pay action */}
            <div className="rounded-brand-md bg-success-subtle/90 border border-success/25 p-3.5 text-caption space-y-1.5">
              <div className="flex items-center gap-2 text-success-strong font-bold text-[13px]">
                <Icon name="shield" size="sm" filled className="text-success-strong shrink-0" />
                <span>TutorHub giữ học phí từng buổi</span>
              </div>
              <p className="text-success-strong leading-relaxed">
                Số tiền <strong>{formatCurrency(totalPrice)}</strong> được TutorHub giữ an toàn. Gia sư chỉ nhận tiền sau khi buổi học hoàn thành và hết 12 giờ phản hồi nếu không có khiếu nại.
              </p>
              <div className="flex flex-wrap items-center gap-x-3 gap-y-1 pt-0.5 text-[11px] text-success-strong font-medium">
                <span className="inline-flex items-center gap-1">
                  <Icon name="check_circle" size="xs" className="text-success-strong" />
                  Không chuyển trực tiếp cho gia sư
                </span>
                <span className="inline-flex items-center gap-1">
                  <Icon name="check_circle" size="xs" className="text-success-strong" />
                  Hoàn tiền theo kết quả khiếu nại
                </span>
              </div>
            </div>

            {selectedMethod === 'wallet' ? (
              hasEnoughWalletBalance ? (
                <Button
                  variant="success"
                  size="lg"
                  fullWidth
                  loading={loading}
                  disabled={paymentDisabled || loadingWallet}
                  onClick={handlePayWallet}
                  className="h-auto min-h-[3.25rem] py-3 px-4 text-center text-[14px] leading-snug"
                  icon={!loading && <Icon name="flash_on" size="sm" />}
                >
                  {paymentDisabled
                    ? 'Đơn giữ chỗ đã hết hạn'
                    : <span>Thanh toán <Money value={totalPrice} className="whitespace-nowrap" /> bằng ví</span>}
                </Button>
              ) : (
                <div className="space-y-2">
                  <Button
                    onClick={() => setTopUpOpen(true)}
                    disabled={paymentDisabled || loadingWallet || !wallet}
                    variant="primary"
                    size="lg"
                    fullWidth
                    icon={<Icon name="add_circle" size="sm" />}
                    className="h-auto min-h-[3.25rem] py-3 px-4 text-center text-[14px] leading-snug"
                  >
                    {paymentDisabled ? 'Đơn giữ chỗ đã hết hạn' : <span>Nạp thêm <Money value={suggestedTopUp} className="whitespace-nowrap" /></span>}
                  </Button>
                  <p className="text-[12px] text-holding-strong text-center">
                    Sau khi nạp xong, vui lòng <button type="button" onClick={loadWallet} disabled={loadingWallet} className="underline font-bold text-brand-primary-700">{loadingWallet ? 'đang làm mới...' : 'bấm vào đây để làm mới số dư'}</button>.
                  </p>
                </div>
              )
            ) : (
              <Button
                variant="primary"
                size="lg"
                fullWidth
                loading={loading}
                disabled={paymentDisabled}
                onClick={handlePayVNPay}
                className="h-auto min-h-[3.25rem] py-3 px-4 text-center text-[14px] leading-snug"
                icon={!loading && <Icon name="lock" size="sm" />}
              >
                {paymentDisabled
                  ? 'Đơn giữ chỗ đã hết hạn'
                  : <span>Thanh toán <Money value={totalPrice} className="whitespace-nowrap" /> qua VNPAY</span>}
              </Button>
            )}

            <p className="text-center text-caption text-fg-secondary">
              {selectedMethod === 'vnpay'
                ? 'Bạn sẽ được chuyển đến VNPAY để thanh toán. Hợp đồng được kích hoạt ngay sau khi xác nhận.'
                : 'Hợp đồng và các buổi học sẽ được kích hoạt ngay sau khi thanh toán bằng ví.'}
            </p>
          </Card>

          <div className="text-center lg:hidden">
            <Link
              to={servicePath}
              className="text-caption text-fg-secondary hover:text-brand-primary-700 font-semibold inline-flex items-center gap-1 transition-colors"
            >
              <Icon name="arrow_back" size="xs" />
              Chọn gia sư hoặc khóa học khác
            </Link>
          </div>
        </div>
      </div>
      <CheckoutTopUpDialog
        open={topUpOpen}
        onClose={() => setTopUpOpen(false)}
        shortfall={shortfall}
        suggestedTopUp={suggestedTopUp}
        expired={paymentDisabled}
        onRefresh={refreshTopUpBalance}
      />
    </div>
  );
}
