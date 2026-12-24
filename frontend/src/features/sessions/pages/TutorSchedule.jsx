import React, { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useLocation, useSearchParams } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import sessionService from '@/features/sessions/api/session.service';
import { sessionKeys, useMySessions } from '@/features/sessions/hooks/useMySessions';
import { enrollmentKeys, useMyEnrollments } from '@/features/enrollments/hooks/useMyEnrollments';
import { classifyTeachingSessions, minTeachingStart, schedulingItem, teachingWeek, unscheduledGroups, validCalendarDay, vietnamDay } from '@/features/sessions/utils/tutorSchedule';
import { CardSkeleton } from '@/shared/components/common/Skeleton';
import EmptyState from '@/shared/components/common/EmptyState';
import ErrorState from '@/shared/components/common/ErrorState';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Tabs from '@/shared/components/ui/Tabs';
import { useToast } from '@/shared/components/ui/Toast';
import WorkspacePageHeader from '@/shared/components/layout/WorkspacePageHeader';
import TeachingSessionCard from '@/features/tutors/components/TeachingSessionCard';
import TeachingWeek from '@/features/tutors/components/TeachingWeek';
import UnscheduledClassGroup from '@/features/sessions/components/UnscheduledClassGroup';
import { scheduleConflicts } from '@/features/sessions/utils/recurringSchedule';
import { removeSavedDrafts, validateBatchSize } from '@/features/sessions/utils/scheduling';

export default function TutorSchedule() {
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);
  const queryClient = useQueryClient();
  const [params, setParams] = useSearchParams();
  const location = useLocation();
  const toast = useToast();
  const activeTab = ['upcoming', 'unscheduled', 'past'].includes(params.get('tab')) ? params.get('tab') : params.get('filter') === 'unscheduled' ? 'unscheduled' : 'upcoming';
  const view = params.get('view') === 'week' ? 'week' : 'list';
  const enrollmentFilter = params.get('enrollmentId');
  const expandedGroup = params.get('group') ?? enrollmentFilter;

  const sessionsQuery = useMySessions(userId, { retry: false });
  const enrollmentsQuery = useMyEnrollments(userId, { retry: false });

  const sessions = useMemo(
    () => (Array.isArray(sessionsQuery.data) ? sessionsQuery.data : []),
    [sessionsQuery.data],
  );
  const enrollments = useMemo(
    () => enrollmentsQuery.data?.items || [],
    [enrollmentsQuery.data],
  );
  const loading = Boolean(userId) && (sessionsQuery.isPending || enrollmentsQuery.isPending);
  const error = (!sessionsQuery.data && sessionsQuery.error) || (!enrollmentsQuery.data && enrollmentsQuery.error);
  const retryFailed = () => {
    if (sessionsQuery.isError || !sessionsQuery.data) void sessionsQuery.refetch();
    if (enrollmentsQuery.isError || !enrollmentsQuery.data) void enrollmentsQuery.refetch();
  };

  const [now, setNow] = useState(Date.now);
  const [values, setValues] = useState({});
  const [saveErrors, setSaveErrors] = useState({});
  const [batchErrors, setBatchErrors] = useState({});
  const [busyKey, setBusyKey] = useState(null);
  const submitting = useRef(false);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 60000);
    return () => window.clearInterval(timer);
  }, []);

  const change = (changes, replace = false) => setParams(previous => {
    const next = new URLSearchParams(previous);
    Object.entries(changes).forEach(([key, value]) => value == null ? next.delete(key) : next.set(key, value));
    return next;
  }, { replace });
  const calendar = useMemo(() => classifyTeachingSessions(sessions, now), [sessions, now]);
  const allGroups = useMemo(() => unscheduledGroups(enrollments, sessions), [enrollments, sessions]);
  const drafts = useMemo(() => allGroups.flatMap(enrollment => enrollment.unscheduledSessions.flatMap(session => {
    if (!values[session.id]) return [];
    try { return [schedulingItem(session.id, values[session.id], enrollment.sessionDurationMinutes)]; }
    catch { return []; }
  })), [allGroups, values]);
  const groups = enrollmentFilter ? allGroups.filter(enrollment => enrollment.id === enrollmentFilter) : allGroups;
  const totalUnscheduled = allGroups.reduce((sum, enrollment) => sum + enrollment.unscheduledSessions.length, 0);
  const filteredUnscheduled = groups.reduce((sum, enrollment) => sum + enrollment.unscheduledSessions.length, 0);
  const date = validCalendarDay(params.get('date')) ? params.get('date') : vietnamDay(now);
  const week = teachingWeek(date);
  const selectedDay = week.includes(params.get('day')) ? params.get('day') : null;
  const dated = activeTab === 'past' ? calendar.past : calendar.upcoming;
  const visible = view === 'week' ? dated.filter(session => {
    const day = vietnamDay(session.startAt);
    return selectedDay ? day === selectedDay : day >= week[0] && day <= week[6];
  }) : dated;
  const returnTo = location.pathname + location.search;
  const switchTab = tab => change({ tab, filter: null });

  const save = async (key, source, duration, batch = false) => {
    if (submitting.current) return;
    let items;
    try {
      items = source.filter(session => values[session.id]).map(session => schedulingItem(session.id, values[session.id], duration));
      validateBatchSize(items);
      const conflicts = scheduleConflicts(items, sessions, Date.now(), drafts);
      if (Object.keys(conflicts).length) throw new Error(Object.values(conflicts)[0]);
    } catch (err) { toast.error(err.message); return; }
    const ownerId = userId;
    submitting.current = true; setBusyKey(key);
    setSaveErrors(previous => { const next = { ...previous }; items.forEach(item => delete next[item.sessionId]); return next; });
    if (batch) setBatchErrors(previous => { const next = { ...previous }; delete next[key]; return next; });
    try {
      if (batch) await sessionService.scheduleSessionsBatch(items);
      else await sessionService.scheduleSession(items[0].sessionId, items[0].startAt, items[0].endAt);
      setValues(previous => removeSavedDrafts(previous, items));
      toast.success(`Đã xếp lịch ${items.length} buổi học.`);
      const currentUserId = useAuthStore.getState().user?.id ?? useAuthStore.getState().user?.userId ?? null;
      if (ownerId && currentUserId === ownerId) {
        const affectedEnrollmentIds = [...new Set(source.map(s => s.enrollmentId).filter(Boolean))];
        await Promise.all([
          queryClient.invalidateQueries({ queryKey: sessionKeys.list(ownerId) }),
          ...items.map(item => queryClient.invalidateQueries({ queryKey: sessionKeys.detail(ownerId, item.sessionId) })),
          ...affectedEnrollmentIds.map(eid => queryClient.invalidateQueries({ queryKey: enrollmentKeys.detail(ownerId, eid) })),
        ]);
      }
      setNow(Date.now());
    } catch (err) {
      const message = err?.status === 409 || err?.response?.status === 409
        ? 'Khung giờ này không còn khả dụng hoặc buổi học vừa được cập nhật. Chọn giờ khác hoặc tải lại lịch để kiểm tra.'
        : 'Chưa lưu được lịch học. Thời gian bạn chọn vẫn được giữ lại. Vui lòng thử lại.';
      if (batch) {
        setBatchErrors(previous => ({ ...previous, [key]: message }));
      } else {
        setSaveErrors(previous => ({ ...previous, [items[0].sessionId]: message }));
      }
    } finally { submitting.current = false; setBusyKey(null); }
  };

  return <div className="space-y-6 lg:space-y-8">
    <WorkspacePageHeader title="Lịch giảng dạy" description="Theo dõi và sắp xếp các buổi học của bạn. Thời gian hiển thị theo giờ Việt Nam (UTC+7)." />
    {!loading && !error && <dl aria-label="Tóm tắt lịch giảng dạy" className="flex flex-wrap gap-x-8 gap-y-4 rounded-2xl border border-border bg-surface px-5 py-4 text-body-reg sm:px-6">
      <div><dt className="text-caption text-fg-secondary">Sắp tới / theo lịch hiện tại</dt><dd className="mt-1 text-2xl font-semibold text-fg">{calendar.upcoming.length} <span className="text-caption font-normal text-fg-secondary">buổi</span></dd></div>
      <div><dt className="text-caption text-fg-secondary">Chưa xếp lịch</dt><dd className="mt-1 text-2xl font-semibold text-fg">{totalUnscheduled} <span className="text-caption font-normal text-fg-secondary">buổi · {allGroups.length} lớp</span></dd></div>
      {calendar.past.length > 0 && <div><dt className="text-caption text-fg-secondary">Đã qua giờ, chưa cập nhật</dt><dd className="mt-1 text-2xl font-semibold text-holding-strong">{calendar.past.length} <span className="text-caption font-normal text-fg-secondary">buổi</span></dd></div>}
    </dl>}
    <Tabs value={activeTab} onChange={switchTab} tabs={[
      { key: 'upcoming', label: `Sắp tới (${calendar.upcoming.length})` },
      { key: 'unscheduled', label: `Cần xếp lịch (${filteredUnscheduled})` },
      ...(calendar.past.length || activeTab === 'past' ? [{ key: 'past', label: `Đã qua giờ (${calendar.past.length})` }] : []),
    ]} />
    {loading && <div aria-label="Đang tải lịch giảng dạy" role="status"><CardSkeleton count={3} /></div>}
    {!loading && error && <ErrorState error={error} title="Chưa tải được lịch giảng dạy" onRetry={retryFailed} />}
    {!loading && !error && activeTab !== 'unscheduled' && <>
      <div className="flex flex-wrap items-center justify-between gap-3"><h2 className="text-[18px] font-semibold text-fg">{activeTab === 'past' ? 'Buổi học cần cập nhật' : 'Các buổi dạy của bạn'}</h2><div aria-label="Chế độ xem lịch" className="flex gap-1 rounded-xl border border-border bg-surface p-1">{[['list', 'Danh sách'], ['week', 'Theo tuần']].map(([key, label]) => <Button key={key} variant={view === key ? 'primary' : 'ghost'} aria-pressed={view === key} onClick={() => change({ view: key, day: null })}>{label}</Button>)}</div></div>
      {activeTab === 'past' && <p className="text-body-reg text-fg-secondary">Các buổi đã qua giờ kết thúc nhưng chưa được ghi nhận hoàn thành. Mở chi tiết để kiểm tra và cập nhật.</p>}
      {view === 'week' && <TeachingWeek date={date} day={selectedDay} sessions={dated} onChange={changes => change(changes)} />}
      {selectedDay && view === 'week' && <div className="flex flex-wrap items-center gap-3"><p className="text-caption text-fg-secondary">Đang xem ngày {selectedDay.split('-').reverse().join('/')}</p><Button size="sm" variant="ghost" onClick={() => change({ day: null })}>Xem cả tuần</Button></div>}
      {visible.length ? <ul className="space-y-4">{visible.map(session => <li key={session.id}><TeachingSessionCard session={session} now={now} returnTo={returnTo} past={activeTab === 'past'} /></li>)}</ul>
        : <EmptyState icon="calendar_month" title={view === 'week' ? 'Không có buổi học trong khoảng thời gian này' : activeTab === 'past' ? 'Không có buổi học cần cập nhật' : 'Bạn chưa có lịch dạy sắp tới'} description={view === 'week' ? 'Chọn tuần khác hoặc xem danh sách tất cả buổi học.' : 'Các buổi học sau khi được xếp lịch sẽ xuất hiện tại đây.'} actionLabel={view === 'week' ? 'Xem danh sách' : totalUnscheduled ? 'Xem các buổi cần xếp lịch' : undefined} onAction={() => view === 'week' ? change({ view: 'list', day: null }) : switchTab('unscheduled')} className="max-w-none rounded-2xl shadow-none" />}
    </>}
    {!loading && !error && activeTab === 'unscheduled' && <section aria-labelledby="unscheduled-title" className="space-y-5">
      <div><h2 id="unscheduled-title" className="text-[18px] font-semibold text-fg">Buổi học cần xếp lịch</h2><p className="mt-2 text-body-reg leading-relaxed text-fg-secondary">Nhóm theo học viên và hợp đồng. Chọn một lớp để xem các buổi chưa có lịch.</p></div>
      {enrollmentFilter && <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border bg-surface p-4"><p className="text-caption text-fg-secondary">Đang xem các buổi chưa xếp lịch của lớp đã chọn.</p><Button size="sm" variant="ghost" onClick={() => change({ enrollmentId: null, group: null })}>Xem tất cả lớp</Button></div>}
      <p className="flex items-start gap-2 rounded-xl bg-brand-primary-50 p-4 text-caption leading-relaxed text-fg-secondary"><Icon name="info" size="sm" className="mt-0.5 shrink-0 text-primary" />Xếp lịch trước giờ bắt đầu ít nhất 2 giờ và không trùng với các buổi dạy khác. Giờ Việt Nam (UTC+7).</p>
      {groups.length ? groups.map(enrollment => <UnscheduledClassGroup key={enrollment.id} enrollment={enrollment} open={expandedGroup === enrollment.id} onToggle={open => change({ group: open ? enrollment.id : '' }, true)}
        values={values} min={minTeachingStart(now)} busy={Boolean(busyKey)} busyKey={busyKey} returnTo={returnTo} existing={sessions} drafts={drafts} saveErrors={saveErrors} batchError={batchErrors[enrollment.id]}
        onChange={(id, value) => { setValues(previous => ({ ...previous, [id]: value })); setSaveErrors(previous => { const next = { ...previous }; delete next[id]; return next; }); setBatchErrors(previous => { if (!previous[enrollment.id]) return previous; const next = { ...previous }; delete next[enrollment.id]; return next; }); }}
        onSingle={(session, duration) => save(session.id, [session], duration)}
        onBatch={group => save(enrollment.id, group, enrollment.sessionDurationMinutes, true)} />)
        : <EmptyState icon="calendar_month" title={enrollmentFilter ? 'Không có buổi cần xếp lịch trong lớp này' : 'Không có buổi học nào cần xếp lịch'} description="Các lớp có buổi học chưa được lên lịch sẽ hiển thị tại đây." className="max-w-none rounded-2xl shadow-none" />}
    </section>}
  </div>;
}
