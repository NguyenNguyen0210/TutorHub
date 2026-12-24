import React from 'react';
import { useQuery } from '@tanstack/react-query';
import TeachingSubjects from '@/features/tutors/components/TeachingSubjects';
import { Link } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import tutorService from '@/features/tutors/api/tutor.service';
import userService from '@/features/profile/api/user.service';
import { profileKeys } from '@/features/profile/utils/profileQueries';
import { tutorKeys } from '@/features/tutors/utils/tutorQueries';
import Icon from '@/shared/components/ui/Icon';
import Button from '@/shared/components/ui/Button';
import Card from '@/shared/components/ui/Card';
import Badge from '@/shared/components/ui/Badge';
import StatusIndicator from '@/shared/components/ui/StatusIndicator';
import { formatDateTime } from '@/shared/utils/formatters';
import { accountStatusLabel, applicationManagementAction } from '@/features/tutor-applications/utils/tutorApplicationStatus';

const STATUS = {
  Approved: { label: 'Đã phê duyệt', title: 'Hồ sơ đã được phê duyệt', icon: 'verified', variant: 'success', tone: 'bg-success-subtle text-success-strong', description: 'Hồ sơ giảng dạy của bạn đã được chấp thuận trên TutorHub. Bạn có thể quản lý các gói học và hoạt động giảng dạy của mình.' },
  Pending: { label: 'Chờ xét duyệt', title: 'Hồ sơ đang chờ xét duyệt', icon: 'hourglass_top', variant: 'info', tone: 'bg-brand-primary-50 text-primary', description: 'TutorHub đã tiếp nhận hồ sơ của bạn. Kết quả xét duyệt sẽ được cập nhật tại đây và trong thông báo.' },
  Rejected: { label: 'Không được phê duyệt', title: 'Hồ sơ chưa được phê duyệt', icon: 'description', variant: 'holding', tone: 'bg-holding-subtle text-holding-strong', description: 'Xem lý do xét duyệt, chỉnh sửa thông tin cần thiết và gửi lại hồ sơ để được xem xét.' },
};

export default function ApplicationStatusPage({ application, onEdit, onRefresh, refreshing }) {
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);
  const approved = application.status === 'Approved';
  const enabled = Boolean(userId && approved);

  const accountQuery = useQuery({
    queryKey: profileKeys.account(userId),
    queryFn: ({ signal }) => userService.getMyProfile({ signal }),
    enabled,
    retry: false,
  });
  const tutorProfileQuery = useQuery({
    queryKey: profileKeys.tutorProfile(userId),
    queryFn: ({ signal }) => userService.getMyTutorProfile({ signal }),
    enabled,
    retry: false,
  });
  const servicesQuery = useQuery({
    queryKey: tutorKeys.myServices(userId),
    queryFn: ({ signal }) => tutorService.getMyServices({ signal }),
    enabled,
    retry: false,
  });

  const loading = enabled && servicesQuery.isPending;
  const account = approved ? (accountQuery.data ?? null) : null;
  const profile = approved ? (tutorProfileQuery.data ?? null) : null;
  const services = approved ? (servicesQuery.data ?? null) : null;
  const unavailable = approved && (accountQuery.isError || tutorProfileQuery.isError || servicesQuery.isError);
  const retryFailed = () => {
    if (accountQuery.isError) void accountQuery.refetch();
    if (tutorProfileQuery.isError) void tutorProfileQuery.refetch();
    if (servicesQuery.isError) void servicesQuery.refetch();
  };

  const status = STATUS[application.status];
  if (!status) return <div className="mx-auto max-w-[880px] space-y-4"><h1 className="text-[28px] font-semibold text-fg">Hồ sơ giảng dạy</h1><p className="text-body-reg text-fg-secondary">Chưa xác định được trạng thái hồ sơ. Vui lòng tải lại để kiểm tra.</p><Button variant="outline" onClick={onRefresh} loading={refreshing}>Kiểm tra lại</Button></div>;
  const action = applicationManagementAction(services);
  const accountState = accountStatusLabel(account?.status);
  const hasDetails = Boolean(application.submittedAt || application.reviewedAt || (approved && (accountState || account?.role === 'Tutor')));
  return <div className="mx-auto max-w-[880px] space-y-6">
    <header><h1 className="text-[28px] font-semibold tracking-tight text-fg">Hồ sơ giảng dạy</h1><p className="mt-2 text-body-reg leading-relaxed text-fg-secondary">Theo dõi trạng thái xét duyệt và quản lý hồ sơ gia sư.</p></header>
    <Card as="section" padding="lg" variant="outlined" className="rounded-2xl" aria-labelledby="application-status-title">
      {approved ? <div><StatusIndicator variant="success" icon="check_circle">Hồ sơ đã duyệt</StatusIndicator><h2 id="application-status-title" className="mt-3 text-xl font-semibold text-fg">{status.title}</h2></div>
        : <div className="flex items-start gap-4"><span className={`flex h-12 w-12 shrink-0 items-center justify-center rounded-xl ${status.tone}`}><Icon name={status.icon} size="lg" /></span><div className="min-w-0"><Badge variant={status.variant} dot>{status.label}</Badge><h2 id="application-status-title" className="mt-3 text-xl font-semibold text-fg">{status.title}</h2></div></div>}
      <p className="mt-4 text-body-reg leading-relaxed text-fg-secondary">{status.description}</p>
      {hasDetails && <dl className="mt-6 grid gap-4 border-t border-border pt-5 text-body-reg sm:grid-cols-2">
        {application.submittedAt && <div><dt className="text-fg-secondary">Ngày gửi hồ sơ</dt><dd className="mt-1 font-medium text-fg">{formatDateTime(application.submittedAt)}</dd></div>}
        {application.reviewedAt && <div><dt className="text-fg-secondary">{approved ? 'Ngày phê duyệt' : 'Ngày xét duyệt'}</dt><dd className="mt-1 font-medium text-fg">{formatDateTime(application.reviewedAt)}</dd></div>}
        {approved && accountState && <div><dt className="text-fg-secondary">Trạng thái tài khoản</dt><dd className="mt-1 font-medium text-fg">{accountState}</dd></div>}
        {approved && account?.role === 'Tutor' && <div><dt className="text-fg-secondary">Vai trò</dt><dd className="mt-1 font-medium text-fg">Gia sư</dd></div>}
      </dl>}
      {application.status === 'Rejected' && <div className="mt-5 space-y-2 rounded-xl bg-holding-subtle p-4 text-body-reg"><h3 className="font-semibold text-holding-strong">Lý do xét duyệt</h3><p className="whitespace-pre-wrap break-words leading-relaxed text-fg-secondary">{application.rejectionReason || 'Chưa có lý do chi tiết. Vui lòng liên hệ hỗ trợ để được hướng dẫn trước khi gửi lại.'}</p></div>}
    </Card>
    <Card as="section" padding="lg" variant="outlined" className="space-y-4 rounded-2xl" aria-labelledby="application-actions-title">
      <div><h2 id="application-actions-title" className="text-lg font-semibold text-fg">{approved ? 'Quản lý hoạt động giảng dạy' : application.status === 'Rejected' ? 'Cập nhật hồ sơ' : 'Theo dõi hồ sơ'}</h2><p className="mt-2 text-body-reg leading-relaxed text-fg-secondary">{approved ? 'Quản lý các gói học hoặc xem hồ sơ mà học viên có thể truy cập.' : application.status === 'Rejected' ? 'Thông tin đã gửi được giữ lại để bạn chỉnh sửa và bổ sung.' : 'Bạn có thể kiểm tra lại trạng thái hoặc liên hệ hỗ trợ khi cần.'}</p></div>
      <div className="flex flex-wrap items-center gap-3">
        {approved ? <><Button as={Link} to={action.path} disabled={loading} icon={<Icon name="menu_book" size="sm" />}>{loading ? 'Đang tải gói học…' : action.label}</Button>{profile?.profileId && <Button as={Link} to={`/tutors/${profile.profileId}`} target="_blank" rel="noopener noreferrer" variant="outline" icon={<Icon name="open_in_new" size="sm" />}>Xem hồ sơ công khai</Button>}</>
          : application.status === 'Rejected' ? <Button onClick={onEdit} icon={<Icon name="edit" size="sm" />}>Chỉnh sửa và gửi lại</Button>
          : <Button variant="outline" onClick={onRefresh} loading={refreshing} icon={<Icon name="refresh" size="sm" />}>Kiểm tra trạng thái</Button>}
        {!approved && <Button as="a" href="mailto:support@tutorhub.vn" variant="ghost">Liên hệ hỗ trợ</Button>}
      </div>
      {approved && unavailable && <div className="flex flex-wrap items-center gap-3"><p className="text-caption text-fg-secondary">Chưa tải đủ thông tin hồ sơ và gói học.</p><Button variant="ghost" size="sm" onClick={retryFailed}>Thử lại</Button></div>}
      {approved && <Link to="/tutor/dashboard" className="inline-flex min-h-11 items-center text-body-reg font-medium text-primary hover:underline">Quay về Tổng quan</Link>}
    </Card>
    {approved && <TeachingSubjects />}
  </div>;
}
