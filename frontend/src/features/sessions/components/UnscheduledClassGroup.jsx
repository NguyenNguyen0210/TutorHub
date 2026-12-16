import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import Avatar from '@/shared/components/ui/Avatar';
import Badge from '@/shared/components/ui/Badge';
import Button from '@/shared/components/ui/Button';
import { schedulingItem } from '@/features/sessions/utils/tutorSchedule';
import { formatDateTime } from '@/shared/utils/formatters';
import { scheduleConflicts } from '@/features/sessions/utils/recurringSchedule';
import { MAX_BATCH_SIZE, scheduleBatches } from '@/features/sessions/utils/scheduling';
import RecurringSchedulePlanner from './RecurringSchedulePlanner';
import { Progress } from '@/shared/components/ui/Callout';

export default function UnscheduledClassGroup({ enrollment, open, onToggle, values, onChange, min, busy, busyKey, onSingle, onBatch, returnTo, existing = [], drafts = [], saveErrors = {}, batchError = null }) {
  const [mode, setMode] = useState('single');
  const [showAll, setShowAll] = useState(false);
  const [selectedGroup, setSelectedGroup] = useState('');
  const batches = scheduleBatches(enrollment.unscheduledSessions, values);
  const groupKey = group => group.map(session => session.id).join(',');
  const selected = batches.length === 1 ? batches[0] : batches.find(group => groupKey(group) === selectedGroup);
  const filledCount = batches.reduce((count, group) => count + group.length, 0);
  const duration = enrollment.sessionDurationMinutes || 60;
  const items = [], invalid = {};
  enrollment.unscheduledSessions.forEach(session => { if (values[session.id]) { try { items.push(schedulingItem(session.id, values[session.id], duration)); } catch { invalid[session.id] = 'Chọn ngày giờ hợp lệ.'; } } });
  const errors = { ...scheduleConflicts(items, existing, Date.now(), drafts), ...invalid };
  const firstError = selected?.find(session => errors[session.id]);
  const errorCount = enrollment.unscheduledSessions.filter(session => errors[session.id] || saveErrors[session.id]).length;
  const scheduled = existing.filter(session => session.enrollmentId === enrollment.id && session.startAt && session.status !== 'Cancelled').length;
  return <details open={open} onToggle={event => { if (event.currentTarget.open !== open) onToggle(event.currentTarget.open); }}
    className="rounded-2xl border border-border bg-surface">
    <summary aria-label={`Lớp của ${enrollment.studentName || 'học viên'}: ${enrollment.unscheduledSessions.length} buổi chưa xếp lịch`} className="cursor-pointer rounded-2xl p-5 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring sm:p-6">
      <span className="ml-2 inline-flex max-w-[calc(100%_-_2rem)] align-top flex-col gap-3">
        <span className="flex items-center gap-3"><Avatar src={enrollment.studentAvatarUrl} name={enrollment.studentName} /><span className="min-w-0"><span className="block font-semibold text-fg">{enrollment.studentName || 'Học viên'}</span><span className="mt-1 block text-caption text-fg-secondary">{enrollment.subjectName}</span></span></span>
        <span className="text-body-reg font-medium text-fg">{enrollment.serviceTitle || enrollment.subjectName}</span>
        <span className="flex flex-wrap items-center gap-3"><Badge variant="neutral">{enrollment.unscheduledSessions.length} buổi chưa xếp lịch</Badge><span className="text-caption text-fg-secondary">{duration} phút/buổi</span></span>
        <span className="space-y-2"><span className="block text-caption text-fg-secondary">{scheduled}/{enrollment.totalSessions} buổi đã có lịch</span><Progress value={enrollment.totalSessions ? scheduled / enrollment.totalSessions * 100 : 0} label="Tiến độ xếp lịch của lớp" /></span>
        {errorCount > 0 && <span className="text-caption font-medium text-danger-strong">{errorCount} buổi cần kiểm tra thời gian hoặc lưu lại</span>}
        <span className="text-caption font-medium text-primary">{open ? 'Thu gọn danh sách buổi học' : 'Xem các buổi chưa có lịch'}</span>
      </span>
    </summary>
    <div className="space-y-4 border-t border-border p-4 sm:p-6">
      <div className="flex flex-wrap items-center justify-between gap-3"><p className="max-w-md text-caption leading-relaxed text-fg-secondary">Ưu tiên buổi #{enrollment.unscheduledSessions[0]?.sessionNumber}. Bạn có thể xếp từng buổi hoặc chỉ những buổi đã chọn thời gian.</p><Button variant="outline" as={Link} to={`/tutor/enrollments/${enrollment.id}`} state={{ scheduleReturn: returnTo }} size="sm">Xem lớp học</Button></div>
      <div className="flex flex-wrap gap-2" aria-label="Cách xếp lịch">{[['single', 'Xếp từng buổi'], ['weekly', 'Lịch lặp hàng tuần']].map(([key, label]) => <Button key={key} variant={mode === key ? 'primary' : 'outline'} aria-pressed={mode === key} disabled={busy} onClick={() => setMode(key)}>{label}</Button>)}</div>
      {mode === 'weekly' && <RecurringSchedulePlanner enrollment={enrollment} existing={existing} drafts={drafts} busy={busy} onApply={preview => { preview.forEach(item => onChange(item.id, item.local)); setMode('single'); setShowAll(true); }} />}
      {mode === 'single' && <>
      {batches.length > 1 && (
        <fieldset disabled={busy} className="rounded-xl border border-border p-4">
          <legend className="px-1 font-semibold">Chọn nhóm buổi học cần lưu</legend>
          <p className="text-body-reg text-fg-secondary">
            Đã nhập giờ cho {filledCount} buổi. Mỗi lần lưu tối đa {MAX_BATCH_SIZE} buổi theo thứ tự trong lớp.
            Các buổi còn lại vẫn giữ giờ đã nhập trên trang này.
          </p>
          <div className="mt-2 flex flex-wrap gap-x-5">
            {batches.map(group => (
              <label key={groupKey(group)} className="flex min-h-11 cursor-pointer items-center gap-2 text-body-reg">
                <input type="radio" name={`batch-${enrollment.id}`} checked={group === selected}
                  onChange={() => setSelectedGroup(groupKey(group))} />
                Buổi #{group[0].sessionNumber}{group.length > 1 && ` – #${group.at(-1).sessionNumber} (${group.length} buổi)`}
              </label>
            ))}
          </div>
        </fieldset>
      )}
      <ul className="divide-y divide-border">{(showAll ? enrollment.unscheduledSessions : enrollment.unscheduledSessions.slice(0, 3)).map(session => {
        const value = values[session.id] || '';
        let end = '';
        try { if (value) end = formatDateTime(schedulingItem(session.id, value, duration).endAt, 'HH:mm'); } catch { /* The submit handler explains invalid input. */ }
        return <li key={session.id} className="space-y-3 py-4">
          <div className="flex flex-wrap items-center justify-between gap-2"><span className="font-semibold text-fg">Buổi #{session.sessionNumber}</span><Link to={`/tutor/sessions/${session.id}`} state={{ scheduleReturn: returnTo }} className="inline-flex min-h-11 items-center text-caption font-medium text-primary">Xem buổi học</Link></div>
          <div className="flex flex-col gap-3 sm:flex-row sm:items-end">
            <label className="min-w-0 flex-1 text-caption text-fg-secondary" htmlFor={`start-${session.id}`}>Bắt đầu (giờ Việt Nam)<input id={`start-${session.id}`} type="datetime-local" lang="vi" step={60} min={min} value={value} disabled={busy} aria-invalid={Boolean(errors[session.id] || saveErrors[session.id])} aria-describedby={errors[session.id] || saveErrors[session.id] ? `schedule-error-${session.id}` : undefined}
              onChange={event => onChange(session.id, event.target.value)} className="mt-2 h-11 w-full min-w-0 rounded-lg border border-border bg-surface px-3 text-body-reg text-fg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring" /></label>
            <Button variant="outline" disabled={!value || Boolean(errors[session.id]) || busy} loading={busyKey === session.id} onClick={() => onSingle(session, duration)}>{busyKey === session.id ? 'Đang xếp lịch…' : 'Xếp lịch'}</Button>
          </div>
          {end && <p className="text-caption text-fg-secondary">Kết thúc dự kiến: {end} · {duration} phút</p>}
          {(errors[session.id] || saveErrors[session.id]) && <p id={`schedule-error-${session.id}`} role="alert" className="text-caption text-danger-strong">{errors[session.id] || saveErrors[session.id]}</p>}
        </li>;
      })}</ul>
      {enrollment.unscheduledSessions.length > 3 && <Button variant="ghost" disabled={busy} onClick={() => setShowAll(value => !value)}>{showAll ? 'Thu gọn các buổi học' : `Xem thêm ${enrollment.unscheduledSessions.length - 3} buổi học`}</Button>}
      {batchError && <p role="alert" className="text-caption text-danger-strong">{batchError}</p>}
      <div className="flex flex-wrap items-center justify-between gap-3 border-t border-border pt-4"><p aria-live="polite" className="text-caption text-fg-secondary">
        {batches.length > 1 && !selected ? 'Chọn một nhóm ở đầu danh sách để lưu lịch.' : `Đã chọn ${selected?.length ?? 0}/${filledCount} buổi đã nhập giờ.`}
      </p><Button disabled={!selected || busy} loading={busyKey === enrollment.id} onClick={() => {
        if (!firstError) { onBatch(selected); return; }
        setShowAll(true);
        window.requestAnimationFrame(() => document.getElementById(`start-${firstError.id}`)?.focus());
      }}>{busyKey === enrollment.id ? 'Đang xếp lịch…' : firstError ? 'Kiểm tra xung đột' : selected ? `Xác nhận xếp ${selected.length} buổi` : 'Xếp lịch đã chọn'}</Button></div>
      </>}
    </div>
  </details>;
}
