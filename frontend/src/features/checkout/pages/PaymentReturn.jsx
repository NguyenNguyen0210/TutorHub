import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useSearchParams, Link, useNavigate } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import paymentService from '@/features/payments/api/payment.service';
import bookingService from '@/features/bookings/api/booking.service';
import { bookingKeys, invalidateAfterBookingPaid } from '@/features/bookings/utils/bookingQueries';
import { invalidateStudentWallet } from '@/features/student-wallets/hooks/useStudentWallet';
import tutorService from '@/features/tutors/api/tutor.service';
import { getPaymentReturnMessage, watchPaymentReturn } from '@/features/checkout/utils/paymentReturn';
import Money from '@/shared/components/ui/Money';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Callout from '@/shared/components/ui/Callout';
import Icon from '@/shared/components/ui/Icon';
import { Spinner } from '@/shared/components/ui/StatCard';

export default function PaymentReturn() {
  const [searchParams] = useSearchParams();
  // A different signed return must start with a fresh check and its own polling window.
  return <PaymentResult key={searchParams.toString()} searchParams={searchParams} />;
}

function PaymentResult({ searchParams }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);

  const [verifying, setVerifying] = useState(true);
  const [polling, setPolling] = useState(false);
  const [result, setResult] = useState(null);
  const [countdown, setCountdown] = useState(10);
  const [autoRedirectPaused, setAutoRedirectPaused] = useState(false);
  const redirectTimerRef = useRef(null);
  const invalidatedRef = useRef(false);
  const [verificationAttempt, setVerificationAttempt] = useState(0);
  const paymentCompleted = result?.success === true && result?.status === 'Completed';
  const isPending = result?.status === 'Pending' || Boolean(result?.success && !result?.status);
  const isUnverified = result?.status === 'Unverified';
  const isRefundPending = result?.status === 'RefundPending';
  const isRefunded = result?.status === 'Refunded';

  useEffect(() => {
    setVerifying(true);
    setAutoRedirectPaused(false);
    return watchPaymentReturn(
      signal => paymentService.processPaymentReturn(searchParams, { signal }),
      (data, checkingAutomatically) => {
        setResult(data);
        setPolling(checkingAutomatically);
        setVerifying(false);
      },
      { autoPoll: verificationAttempt === 0 },
    );
  }, [searchParams, verificationAttempt]);

  const isTopUp = Boolean(
    result?.merchantReference?.startsWith('TOPUP') ||
    searchParams.get('vnp_TxnRef')?.startsWith('TOPUP')
  );

  const validBookingId = result?.bookingId && result.bookingId !== '00000000-0000-0000-0000-000000000000'
    ? result.bookingId
    : null;

  useEffect(() => {
    if (!paymentCompleted || !userId || invalidatedRef.current) return;
    invalidatedRef.current = true;
    if (isTopUp) {
      void invalidateStudentWallet(queryClient, userId);
    } else {
      void invalidateAfterBookingPaid(queryClient, userId, validBookingId, { includeWalletBalance: true });
    }
  }, [isTopUp, paymentCompleted, queryClient, userId, validBookingId]);

  const shouldLoadBooking = Boolean(paymentCompleted && !isTopUp && validBookingId && userId);
  const bookingQuery = useQuery({
    queryKey: bookingKeys.detail(userId, validBookingId),
    queryFn: ({ signal }) => bookingService.getBookingById(validBookingId, { signal }),
    enabled: shouldLoadBooking,
    staleTime: 0,
    refetchOnMount: 'always',
    retry: false,
  });

  // Never treat a stale Holding entry from checkout cache as the post-payment verification state.
  const awaitingFreshBooking = shouldLoadBooking && bookingQuery.isFetching && bookingQuery.data?.status === 'Holding';
  const booking = !shouldLoadBooking || awaitingFreshBooking ? null : (bookingQuery.data ?? null);

  const serviceQuery = useQuery({
    queryKey: bookingKeys.service(booking?.serviceId),
    queryFn: ({ signal }) => tutorService.getServiceById(booking.serviceId, { signal }),
    enabled: Boolean(shouldLoadBooking && booking?.serviceId),
    retry: false,
  });
  const service = shouldLoadBooking && booking?.serviceId ? (serviceQuery.data ?? null) : null;
  const loadingDetails = shouldLoadBooking && (
    bookingQuery.isPending ||
    awaitingFreshBooking ||
    (Boolean(booking?.serviceId) && serviceQuery.isPending)
  );

  const stopAutoRedirect = useCallback(() => {
    clearInterval(redirectTimerRef.current);
    redirectTimerRef.current = null;
    setAutoRedirectPaused(true);
  }, []);

  useEffect(() => {
    window.addEventListener('beforeprint', stopAutoRedirect);
    return () => window.removeEventListener('beforeprint', stopAutoRedirect);
  }, [stopAutoRedirect]);

  useEffect(() => {
    clearInterval(redirectTimerRef.current);
    if (!paymentCompleted || verifying || loadingDetails || autoRedirectPaused) return undefined;
    let remaining = 10;
    setCountdown(remaining);
    redirectTimerRef.current = setInterval(() => {
      remaining -= 1;
      setCountdown(remaining);
      if (remaining === 0) {
        clearInterval(redirectTimerRef.current);
        redirectTimerRef.current = null;
        navigate(isTopUp ? '/student/wallet' : '/student/dashboard', { replace: true });
      }
    }, 1000);
    return () => clearInterval(redirectTimerRef.current);
  }, [paymentCompleted, verifying, loadingDetails, autoRedirectPaused, isTopUp, navigate]);

  const handlePrint = () => {
    stopAutoRedirect();
    window.print();
  };

  if (verifying) {
    return (
      <div className="min-h-[60vh] flex items-center justify-center p-4">
        <Card padding="lg" className="w-full max-w-xl text-center space-y-4">
          <div className="w-16 h-16 mx-auto rounded-full flex items-center justify-center bg-brand-primary-50 text-brand-primary-600">
            <Spinner size="lg" label="Đang xác nhận thanh toán" />
          </div>
          <h2 className="text-headline-2 text-fg">Đang xác nhận thanh toán</h2>
          <p className="text-caption text-fg-muted">
            Vui lòng chờ kết quả giao dịch.
          </p>
        </Card>
      </div>
    );
  }

  const isSuccess = paymentCompleted;
  const bookingConfirmed = booking?.status === 'Paid' || Boolean(booking?.enrollment);
  const totalSessions = booking?.enrollment?.totalSessions || booking?.totalSessions;
  const serviceTitle = service?.title || booking?.serviceTitle || booking?.subjectName;
  const tutorName = booking?.tutorName || service?.tutor?.fullName;

  return (
    <div className="min-h-[60vh] flex items-center justify-center p-4">
      <Card padding="lg" className="w-full max-w-xl text-center space-y-5 p-4 sm:p-6">
        <div
          className={
            isSuccess || isRefunded
              ? 'w-20 h-20 mx-auto rounded-full flex items-center justify-center bg-success-strong text-white'
              : isPending || isRefundPending || isUnverified
                ? 'w-20 h-20 mx-auto rounded-full flex items-center justify-center bg-holding-subtle text-holding-strong'
                : 'w-20 h-20 mx-auto rounded-full flex items-center justify-center bg-danger-subtle text-danger border-4 border-danger/10'
          }
          role="img"
          aria-label={isSuccess ? 'Thanh toán thành công' : isRefunded ? 'Đã hoàn tiền' : isPending ? 'Đang chờ xác nhận' : isRefundPending ? 'Đang chờ hoàn tiền' : isUnverified ? 'Chưa thể xác minh giao dịch' : 'Thanh toán chưa được xác nhận'}
        >
          <Icon name={isSuccess || isRefunded ? 'check' : isPending || isRefundPending || isUnverified ? 'hourglass_top' : 'close'} size="xl" strokeWidth={3} />
        </div>

        <div className="space-y-1" aria-live="polite">
          <h1 className="text-headline-1 text-fg">
            {isSuccess
              ? (isTopUp ? 'Nạp tiền vào ví thành công!' : "Thanh toán thành công!")
              : isRefunded
                ? 'Khoản thanh toán đã được hoàn tiền'
                : isPending ? 'Giao dịch đang chờ xác nhận' : isRefundPending ? 'Khoản thanh toán đang chờ hoàn tiền' : isUnverified ? 'Chưa thể xác minh giao dịch' : 'Thanh toán chưa được xác nhận'}
          </h1>
          <p className="text-caption text-fg-muted">
            {isSuccess && !isTopUp && bookingConfirmed
              ? 'Thanh toán đã được xác nhận. TutorHub đang giữ học phí cho các buổi học trong gói.'
              : getPaymentReturnMessage(result, isTopUp)}
          </p>
        </div>

        {!isUnverified && (
        <dl className="p-4 sm:p-5 rounded-brand-md bg-neutral-50 border border-border space-y-3 text-left text-caption">
          {!isTopUp && isSuccess && (
            <>
              <div className="grid grid-cols-[90px_minmax(0,1fr)] gap-3 pb-2 border-b border-border">
                <dt className="text-fg-muted">Gói học:</dt>
                <dd className="min-w-0 font-semibold leading-relaxed text-fg">{serviceTitle || (loadingDetails ? 'Đang tải thông tin…' : 'Chưa tải được tên gói học')}</dd>
              </div>
              <div className="grid grid-cols-[90px_minmax(0,1fr)] gap-3 pb-2 border-b border-border">
                <dt className="text-fg-muted">Gia sư:</dt>
                <dd className="min-w-0 font-semibold text-fg">{tutorName || (loadingDetails ? 'Đang tải thông tin…' : 'Chưa tải được thông tin gia sư')}</dd>
              </div>
            </>
          )}
          <div className="flex flex-wrap justify-between gap-x-3 gap-y-1 pb-2 border-b border-border">
            <dt className="text-fg-muted">Cổng thanh toán:</dt>
            <dd className="font-semibold text-fg">Cổng thanh toán VNPAY</dd>
          </div>
          {result?.transactionNo && (
            <div className="flex flex-wrap justify-between gap-x-3 gap-y-1 pb-2 border-b border-border">
              <dt className="text-fg-muted">Mã giao dịch VNPAY:</dt>
              <dd className="min-w-0 break-all font-mono font-bold text-fg">{result.transactionNo}</dd>
            </div>
          )}
          {result?.merchantReference && (
            <div className="flex flex-wrap justify-between gap-x-3 gap-y-1 pb-2 border-b border-border">
              <dt className="text-fg-muted">{isTopUp ? 'Mã yêu cầu nạp:' : 'Mã đơn đặt chỗ:'}</dt>
              <dd className="min-w-0 break-all font-mono font-bold text-brand-primary-700">
                {result.merchantReference}
              </dd>
            </div>
          )}
          <div className="flex justify-between items-baseline pt-1">
            <dt className="text-fg-muted font-semibold">Số tiền:</dt>
            <dd
              className={
                isSuccess
                  ? 'text-headline-2 text-success-strong font-semibold'
                  : 'text-headline-2 text-fg font-semibold'
              }
            >
              <Money value={result?.amount || 0} />
            </dd>
          </div>
        </dl>
        )}

        {isSuccess ? (
          <>
            <Callout
              variant="success"
              title={isTopUp ? "Tiền đã được cộng vào Ví học viên" : bookingConfirmed ? "TutorHub đã tiếp nhận học phí" : 'Thanh toán đang được xác nhận'}
              icon={<Icon name="verified_user" size="md" />}
              className="text-left"
            >
              {isTopUp ? (
                <ul className="mt-2 list-disc list-outside space-y-1.5 pl-4 leading-relaxed">
                  <li>Số tiền nạp đã được cộng vào ví.</li>
                  <li>Bạn có thể sử dụng ngay để đăng ký bất kỳ khóa học nào.</li>
                  <li>Thông tin giao dịch đã được lưu trong lịch sử ví.</li>
                </ul>
              ) : (
                <ul className="mt-2 list-disc list-outside space-y-1.5 pl-4 leading-relaxed">
                  <li>{bookingConfirmed ? 'Hợp đồng học tập đã chính thức có hiệu lực.' : 'Hợp đồng học tập sẽ được kích hoạt khi giao dịch được xác nhận.'}</li>
                  <li>{bookingConfirmed
                    ? totalSessions ? `Lộ trình của bạn gồm ${totalSessions} buổi học.` : 'Bạn có thể xem lộ trình học trong Bàn học.'
                    : totalSessions ? `Lộ trình gồm ${totalSessions} buổi học và sẽ xuất hiện trong Bàn học sau khi thanh toán được xác nhận.` : 'Bạn có thể xem lộ trình trong Bàn học sau khi thanh toán được xác nhận.'}</li>
                  <li>
                    Học phí được giải ngân sau mỗi buổi học thành công và qua 12 giờ để học viên phản hồi.
                  </li>
                </ul>
              )}
            </Callout>

            {!autoRedirectPaused && !loadingDetails && (
              <p className="text-caption text-fg-muted print:hidden">
                Chuyển đến {isTopUp ? 'Ví học viên' : 'Bàn học'} sau{' '}
                <span className="font-bold text-brand-primary-700 font-mono">{countdown}</span>{' '}giây…
              </p>
            )}
          </>
        ) : isPending ? (
          <Callout
            variant="warning"
            role="status"
            title={isTopUp ? 'Đang chờ cập nhật số dư ví' : 'Chưa kích hoạt khóa học'}
            className="text-left"
          >
            {polling
              ? 'TutorHub tự động kiểm tra mỗi 3 giây trong tối đa 30 giây. Bạn không cần thanh toán lại.'
              : 'Giao dịch vẫn đang chờ xác nhận. Hãy dùng nút bên dưới để kiểm tra lại. Bạn không cần thanh toán lần nữa.'}
          </Callout>
        ) : (
          <Callout
            variant={isRefunded ? 'success' : 'warning'}
            title={isRefunded ? 'Hoàn tiền đã hoàn tất' : isRefundPending ? 'Thông tin hoàn tiền' : isUnverified ? 'Không thể kết nối máy chủ xác minh' : 'Lưu ý an toàn'}
            className="text-left"
          >
            {isRefunded ? 'Khoản thanh toán phát sinh này đã được hệ thống hoàn lại. Vui lòng lưu mã giao dịch để đối soát nếu cần.'
              : isRefundPending ? 'Khoản thanh toán đã được ghi nhận nhưng đơn đặt chỗ không còn ở trạng thái chờ thanh toán (đã được thanh toán trước đó hoặc đã bị hủy). Hệ thống đã tạo yêu cầu hoàn tiền; vui lòng giữ mã giao dịch để theo dõi.'
              : isUnverified ? 'Lỗi mạng không đồng nghĩa với thanh toán thất bại. Vui lòng bấm Kiểm tra lại giao dịch hoặc xem lịch sử trong Ví học viên.'
              : 'Nếu tài khoản ngân hàng đã bị trừ tiền, vui lòng giữ mã giao dịch và liên hệ hỗ trợ để kiểm tra.'}
          </Callout>
        )}

        <div className="flex flex-col sm:flex-row gap-3 pt-1 print:hidden">
          {isSuccess ? (
            <>
              <Button
                as={Link}
                to={isTopUp ? '/student/wallet' : '/student/dashboard'}
                variant="primary"
                size="lg"
                className="sm:flex-1"
                icon={<Icon name={isTopUp ? 'account_balance_wallet' : 'space_dashboard'} size="sm" />}
              >
                {isTopUp ? 'Xem ví học viên của tôi' : 'Vào bàn học của tôi'}
              </Button>
              <Button
                variant="outline"
                size="lg"
                onClick={handlePrint}
                icon={<Icon name="receipt" size="sm" />}
              >
                In biên lai
              </Button>
            </>
          ) : (
            <>
              {((isPending && !polling) || isUnverified) && (
                <Button variant="primary" size="lg" onClick={() => setVerificationAttempt((attempt) => attempt + 1)} icon={<Icon name="refresh" size="sm" />}>
                  Kiểm tra lại giao dịch
                </Button>
              )}
              <Button
                as={Link}
                to={isTopUp ? '/student/wallet' : '/tutors'}
                variant={isPending || isUnverified ? 'outline' : 'primary'}
                size="lg"
                className="sm:flex-1"
                icon={<Icon name={isTopUp ? 'account_balance_wallet' : 'arrow_back'} size="sm" />}
              >
                {isTopUp ? "Quay lại Ví học viên" : 'Khám phá gia sư khác'}
              </Button>
              {!isPending && !isUnverified && !isRefundPending && !isRefunded && result?.bookingId && result?.bookingId !== '00000000-0000-0000-0000-000000000000' && (
                <Button
                  as={Link}
                  to={`/student/bookings/${result.bookingId}/checkout`}
                  variant="outline"
                  size="lg"
                  icon={<Icon name="refresh" size="sm" />}
                >
                  Thử thanh toán lại
                </Button>
              )}
            </>
          )}
        </div>
      </Card>
    </div>
  );
}
