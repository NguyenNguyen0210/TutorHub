import React, { useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useAuthStore } from '@/features/auth/store/authStore';
import api from '@/shared/api/api';
import { mediaService } from '@/shared/api/media.service';
import { useToast } from '@/shared/components/ui/Toast';
import { labels, studies, describeEntry, resumePayload } from './resume';

const base = '/tutors/me';
const input = 'mt-1 block w-full rounded-xl border border-border bg-surface px-3 py-2 text-sm text-fg';
const action = 'rounded-lg px-3 py-2 text-sm font-semibold text-brand-primary-700 hover:bg-brand-primary-50 disabled:opacity-50';
const statuses = { Approved: 'Đã duyệt', Pending: 'Chờ duyệt', Rejected: 'Bị từ chối' };

export default function TutorResume() {
  const userId = useAuthStore(s => s.user?.id);
  const query = useQuery({ queryKey: ['resume', userId], queryFn: () => api.get(base + '/resume'), enabled: !!userId });
  const [kind, setKind] = useState('educations');
  const [edit, setEdit] = useState(null);
  const [study, setStudy] = useState('Studying');
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const toast = useToast();
  const work = kind === 'experiences';
  const education = kind === 'educations';
  const items = work ? query.data?.experiences || [] : (query.data?.qualifications || []).filter(x => x.kind === kind);
  const today = new Date().toISOString().slice(0, 10);
  const year = Number(today.slice(0, 4));
  function open(item = {}) {
    setEdit(item);
    setStudy(item.studyStatus || 'Studying');
  }
  function field(name, label, options = {}) {
    return <label className="text-sm font-medium">{label}
      <input className={input} name={name} defaultValue={edit?.[name] ?? ''} maxLength={255} required {...options} />
    </label>;
  }
  async function mutate(fn, message) {
    if (busyRef.current || busy) return;
    busyRef.current = true;
    setBusy(true);
    try {
      await fn();
      setEdit(null);
      toast.success(message);
      await query.refetch();
    } catch (e) {
      toast.error(e.message || 'Chưa thể lưu thay đổi.');
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  }
  function submit(event) {
    event.preventDefault();
    if (busyRef.current || busy) return;
    const values = Object.fromEntries(new FormData(event.currentTarget));
    if (work && values.endDate && values.endDate < values.startDate) return toast.error('Ngày kết thúc phải sau ngày bắt đầu.');
    if (education && study !== 'Studying' && Number(values.endYear) < Number(values.startYear)) return toast.error('Năm kết thúc không hợp lệ.');
    if (!work && values.file.size > 5 * 1024 * 1024) return toast.error('Minh chứng không được vượt quá 5 MB.');
    mutate(async () => {
      const proof = work ? null : await mediaService.uploadCertificate(values.file);
      if (!work && !proof?.id) throw new Error('Chưa thể tải minh chứng.');
      const body = resumePayload(kind, values, edit, proof?.id);
      if (work && edit.id) return api.put(base + '/experiences/' + edit.id, body);
      return api.post(base + '/' + kind, body);
    }, work ? 'Đã lưu kinh nghiệm.' : 'Đã gửi yêu cầu xét duyệt.');
  }
  function remove(item) {
    if (busyRef.current || busy) return;
    if (!window.confirm('Gỡ mục này khỏi hồ sơ của bạn?')) return;
    const path = work ? 'experiences' : 'qualifications/' + kind;
    mutate(() => api.delete(base + '/' + path + '/' + item.id), 'Đã gỡ mục.');
  }
  return <section className="space-y-4 rounded-2xl border border-border bg-surface p-5">
    <h2 className="text-lg font-semibold">Hồ sơ chuyên môn</h2>
    <div className="flex flex-wrap gap-1">{Object.entries(labels).map(([key, label]) =>
      <button key={key} type="button" disabled={busy} aria-pressed={kind === key}
        className={action + (kind === key ? ' bg-brand-primary-50 underline' : '')}
        onClick={() => { setKind(key); setEdit(null); }}>{label}</button>)}</div>
    <p className="text-sm text-fg-secondary">{work ? 'Kinh nghiệm tự khai sẽ hiển thị ngay trên hồ sơ công khai.' :
      'Admin sẽ kiểm tra minh chứng trước khi công khai. Bản đã duyệt vẫn hiển thị trong lúc chờ cập nhật.'}</p>
    {query.isError ? <button className={action} onClick={() => query.refetch()}>Tải lại hồ sơ</button> :
      query.isPending ? <p>Đang tải…</p> : <>
      {items.map(item => {
        const pending = items.some(other => other.status === 'Pending' && other.replacesId === item.id);
        return <article key={item.id} className="space-y-1 break-words border-t border-border pt-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <strong>{item.position || item.title}</strong>
            <span className="text-xs font-medium text-fg-secondary">{work ? 'Tự khai' :
              item.status === 'Approved' && item.expiresAt < today && item.expiresAt ? 'Hết hạn' : statuses[item.status]}</span>
          </div>
          <p className="text-sm text-fg-secondary">{describeEntry(item)}</p>
          {item.description && <p className="whitespace-pre-line text-sm">{item.description}</p>}
          {item.rejectionReason && <p className="text-sm text-red-700">{item.rejectionReason}</p>}
          {!edit && !pending && <>
            {item.status !== 'Pending' && <button type="button" className={action} disabled={busy} onClick={() => open(item)}>
              {item.status === 'Rejected' ? 'Nộp lại' : 'Cập nhật'}</button>}
            {item.status !== 'Rejected' && <button type="button" className={action} disabled={busy} onClick={() => remove(item)}>
              {item.status === 'Pending' ? 'Rút yêu cầu' : 'Gỡ mục'}</button>}
          </>}
        </article>;
      })}
      {!edit ? <button type="button" className={action} disabled={busy} onClick={() => open()}>+ Thêm {labels[kind].toLowerCase()}</button> :
        <form className="grid gap-4 border-t border-border pt-4 sm:grid-cols-2" onSubmit={submit}>
          {work ? <>
            {field('organization', 'Tổ chức hoặc nơi làm việc')}{field('position', 'Vị trí')}
            {field('startDate', 'Ngày bắt đầu', { type: 'date', max: today })}
            {field('endDate', 'Ngày kết thúc (bỏ trống nếu còn làm)', { type: 'date', max: today, required: false })}
            <label className="text-sm sm:col-span-2">Mô tả công việc<textarea name="description" className={input} maxLength={1500} defaultValue={edit.description || ''} /></label>
          </> : <>
            {field('institution', education ? 'Trường' : 'Đơn vị cấp')}
            {education ? <>
              {field('degreeLevel', 'Bậc học', { maxLength: 100 })}{field('major', 'Chuyên ngành')}
              <label className="text-sm">Tình trạng học tập<select name="studyStatus" className={input} value={study} onChange={e => setStudy(e.target.value)}>
                {Object.entries(studies).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select></label>
              {field('startYear', 'Năm bắt đầu', { type: 'number', min: 1900, max: year })}
              {study !== 'Studying' && field('endYear', 'Năm kết thúc', { type: 'number', min: 1900, max: year })}
            </> : <>
              {field('title', 'Tên chứng chỉ')}{field('score', 'Điểm (nếu có)', { required: false, maxLength: 80 })}
              {field('issuedAt', 'Ngày cấp', { type: 'date', max: today })}
              {field('expiresAt', 'Ngày hết hạn (nếu có)', { type: 'date', min: today, required: false })}
            </>}
            <label className="text-sm sm:col-span-2">Minh chứng riêng tư · PDF, JPG, PNG · tối đa 5 MB
              <input type="file" className={input} required name="file" accept=".pdf,.jpg,.jpeg,.png" /></label>
          </>}
          <div className="flex gap-2 sm:col-span-2">
            <button type="submit" className="rounded-xl bg-brand-primary-700 px-4 py-2 text-sm font-semibold text-white" disabled={busy}>
              {busy ? 'Đang lưu…' : work ? 'Lưu kinh nghiệm' : 'Gửi xét duyệt'}</button>
            <button type="button" className={action} onClick={() => setEdit(null)} disabled={busy}>Hủy</button>
          </div>
        </form>}
      </>}
  </section>;
}
