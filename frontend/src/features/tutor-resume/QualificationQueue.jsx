import React, { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useAuthStore } from '@/features/auth/store/authStore';
import { useConfirm } from '@/shared/components/ui/Dialog';
import { useToast } from '@/shared/components/ui/Toast';
import api from '@/shared/api/api';
import { describeEntry, labels } from './resume';

const path = '/admin/tutor-qualifications';

export default function QualificationQueue({ onPreview }) {
  const userId = useAuthStore(s => s.user?.id);
  const toast = useToast();
  const confirm = useConfirm();
  const [busy, setBusy] = useState(false);
  const queue = useQuery({ queryKey: ['qualifications', userId], queryFn: () => api.get(path), enabled: !!userId });
  async function decide(item, approve) {
    if (busy) return;
    setBusy(true);
    try {
      let reason;
      const accepted = await confirm({
        title: approve ? 'Duyệt thông tin chuyên môn?' : 'Từ chối yêu cầu?',
        content: item.tutorName + ' · ' + item.title + ' · ' + describeEntry(item),
        danger: !approve, confirmText: approve ? 'Duyệt' : 'Từ chối', requireReason: !approve,
        minReasonLength: 5, maxReasonLength: 1000, reasonLabel: 'Lý do từ chối',
        onConfirmReason: value => { reason = value; },
      });
      if (!accepted) return;
      await api.post([path, item.kind, item.id, 'review'].join('/'), { approve, reason });
      toast.success(approve ? 'Đã công khai trên hồ sơ gia sư.' : 'Đã ghi nhận lý do từ chối.');
    } catch (e) {
      toast.error(e.message || 'Không thể lưu quyết định.');
    } finally {
      await queue.refetch();
      setBusy(false);
    }
  }
  return <details className="rounded-2xl border border-border bg-surface p-4">
    <summary className="cursor-pointer font-semibold">Học vấn và chứng chỉ chờ duyệt {queue.data && '(' + queue.data.length + (queue.data.length === 100 ? '+' : '') + ')'}</summary>
    <div className="mt-3 space-y-4 text-sm">
      <button type="button" className="font-semibold text-brand-primary-700" onClick={() => queue.refetch()}>Làm mới danh sách</button>
      {queue.isError && <p role="alert">Không tải được yêu cầu xét duyệt.</p>}
      {queue.isPending && <p>Đang tải…</p>}
      {queue.data?.length === 0 && <p>Chưa có yêu cầu mới.</p>}
      {queue.data?.map(item => <article key={item.kind + item.id} className="space-y-2 break-words border-t border-border pt-4">
        <p className="text-fg-secondary">{item.tutorName} · {labels[item.kind]} · {item.replacesId ? 'Cập nhật' : 'Thêm mới'} · {new Date(item.submittedAt).toLocaleDateString('vi-VN')}</p>
        <h3 className="font-semibold">{item.title}</h3>
        <p>{describeEntry(item)}</p>
        <div className="flex flex-wrap gap-3">
          <button className="font-semibold text-brand-primary-700" type="button" onClick={() => onPreview({ ...item, mediaId: item.evidenceMediaId })}>Xem minh chứng</button>
          <button className="rounded-lg bg-brand-primary-700 px-3 py-2 font-semibold text-white" type="button" disabled={busy} onClick={() => decide(item, true)}>Duyệt</button>
          <button className="font-semibold text-red-700" type="button" disabled={busy} onClick={() => decide(item, false)}>Từ chối</button>
        </div>
      </article>)}
    </div>
  </details>;
}
