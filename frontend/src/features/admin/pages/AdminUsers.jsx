import React, { useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { useAuthStore } from '@/features/auth/store/authStore';
import adminService from '@/features/admin/api/admin.service';
import WorkspacePageHeader from '@/shared/components/layout/WorkspacePageHeader';
import UserReviewModal, { USER_ROLES, USER_STATES } from '@/features/admin/components/UserReviewModal';
import { AdminStatus, AdminEmpty } from '@/features/admin/components/AdminWorkspacePrimitives';
import { TableSkeleton } from '@/shared/components/common/Skeleton';
import Avatar from '@/shared/components/ui/Avatar';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Input, { Select } from '@/shared/components/ui/Input';
import { formatDateTime } from '@/shared/utils/formatters';

export default function AdminUsers({ embedded = false }) {
  const [params, setParams] = useSearchParams();
  const selfId = useAuthStore(state => state.user?.id);
  const search = params.get('search') || '', role = params.get('role') || '', status = params.get('status') || '';
  const page = Math.max(1, Number(params.get('page')) || 1), id = params.get('userId');
  const [text, setText] = useState(search);
  const timer = useRef(null), opener = useRef(null);
  useEffect(() => { setText(search); }, [search]);
  useEffect(() => () => clearTimeout(timer.current), []);
  const update = (changes, reset = true) => setParams(previous => { const next = new URLSearchParams(previous); if (reset) next.delete('page'); Object.entries(changes).forEach(([key, value]) => value ? next.set(key, value) : next.delete(key)); return next; }, { replace: true, preventScrollReset: true });
  const list = useQuery({ queryKey: ['admin-users', selfId, search, role, status, page], queryFn: () => adminService.getUsers({ search, role, status, pageNumber: page, pageSize: 15 }), retry: false });
  const summary = useQuery({ queryKey: ['admin-users-summary', selfId], queryFn: adminService.getUserSummary, retry: false });
  const counts = summary.data;
  const open = (row, event) => { opener.current = event.currentTarget; update({ userId: row.id }, false); };
  const close = () => {
    update({ userId: '' }, false);
    requestAnimationFrame(() => {
      if (opener.current?.isConnected && opener.current.offsetParent !== null) opener.current.focus();
      else document.querySelector('[aria-label="Tìm người dùng"]')?.focus();
    });
  };
  const rows = list.data?.items || [];
  const kpis = [
    { label: 'Tổng tài khoản', shortLabel: 'Tổng số', value: counts?.total, valueCls: 'text-fg', boxCls: 'bg-brand-primary-50/70 border-brand-primary-100' },
    { label: 'Đang hoạt động', shortLabel: 'Hoạt động', value: counts?.active, valueCls: 'text-success-strong', boxCls: 'bg-success-subtle/80 border-success/20' },
    { label: 'Tạm khóa / Cấm', shortLabel: 'Khóa / Cấm', value: counts ? counts.suspended + counts.banned : null, valueCls: 'text-holding-strong', boxCls: 'bg-holding-subtle/80 border-holding/25' },
  ];

  return (
    <div className="space-y-4 sm:space-y-6">
      {embedded ? (
        <div className="flex justify-end">
          <Button variant="outline" size="sm" loading={list.isFetching || summary.isFetching} onClick={() => { list.refetch(); summary.refetch(); }}>
            Làm mới
          </Button>
        </div>
      ) : (
        <WorkspacePageHeader
          title="Quản lý người dùng"
          description="Theo dõi tài khoản, vai trò và quyền truy cập."
          actions={
            <Button variant="outline" loading={list.isFetching || summary.isFetching} onClick={() => { list.refetch(); summary.refetch(); }}>
              Làm mới
            </Button>
          }
        />
      )}

      {/* Compact single-strip KPIs on mobile, wrapping gracefully at narrow widths / large fonts */}
      <section aria-label="Thống kê tài khoản" className="flex flex-wrap gap-2 sm:grid sm:grid-cols-3 sm:gap-3">
        {kpis.map(({ label, shortLabel, value, valueCls, boxCls }) => (
          <div key={label} className={`flex-1 min-w-[96px] rounded-xl sm:rounded-2xl border px-3 py-2.5 sm:p-4 ${boxCls}`}>
            <h2 className="text-[11px] sm:text-xs font-medium text-fg-secondary truncate">
              <span className="sm:hidden">{shortLabel}</span>
              <span className="hidden sm:inline">{label}</span>
            </h2>
            <p className={`mt-1 sm:mt-2.5 text-xl sm:text-3xl font-semibold tabular-nums leading-tight ${valueCls}`}>
              {value ?? '—'}
            </p>
          </div>
        ))}
      </section>

      {summary.isError && <p role="alert" className="text-sm text-fg-secondary">Chưa tải được thống kê toàn bộ tài khoản.</p>}

      <section className="overflow-hidden rounded-2xl border border-border bg-surface">
        <div className="space-y-3 sm:space-y-4 border-b border-border p-4 sm:p-5">
          <nav aria-label="Vai trò" className="hidden sm:flex gap-5 overflow-x-auto">
            {[['', 'Tất cả'], ...Object.entries(USER_ROLES)].map(([key, label]) => (
              <button
                type="button"
                key={key}
                aria-pressed={role === key}
                onClick={() => update({ role: key })}
                className={`min-h-10 shrink-0 text-sm font-medium rounded px-1 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring ${role === key ? 'text-brand-primary-700 font-semibold' : 'text-fg-secondary hover:text-fg'}`}
              >
                {label}
              </button>
            ))}
          </nav>

          <div className="space-y-2.5 sm:space-y-0 sm:flex sm:flex-wrap sm:gap-3">
            <div className="min-w-0 sm:flex-1">
              <Input
                aria-label="Tìm người dùng"
                value={text}
                placeholder="Tên, email hoặc mã tài khoản…"
                onChange={event => {
                  const value = event.target.value;
                  setText(value);
                  clearTimeout(timer.current);
                  timer.current = setTimeout(() => update({ search: value.trim() }), 300);
                }}
              />
            </div>

            <div className="grid grid-cols-2 gap-2.5 sm:flex sm:gap-3">
              <Select
                aria-label="Vai trò tài khoản"
                value={role}
                onChange={event => update({ role: event.target.value })}
                className="sm:hidden"
              >
                <option value="">Mọi vai trò</option>
                {Object.entries(USER_ROLES).map(([key, label]) => (
                  <option key={key} value={key}>{label}</option>
                ))}
              </Select>
              <Select
                aria-label="Trạng thái tài khoản"
                value={status}
                onChange={event => update({ status: event.target.value })}
                className="sm:w-auto sm:min-w-[180px]"
              >
                <option value="">Mọi trạng thái</option>
                {Object.entries(USER_STATES).map(([key, [label]]) => (
                  <option key={key} value={key}>{label}</option>
                ))}
              </Select>
            </div>
          </div>

          <p className="text-xs font-medium text-fg-secondary">
            {list.isPending ? 'Đang tải…' : list.isError ? 'Chưa tải được kết quả' : `${list.data.totalCount} tài khoản phù hợp`}
          </p>
        </div>

        {list.isPending ? (
          <div className="p-5"><TableSkeleton /></div>
        ) : list.isError ? (
          <AdminEmpty title="Không thể tải người dùng" description="Vui lòng tải lại danh sách.">
            <Button className="mt-4" onClick={() => list.refetch()}>Thử lại</Button>
          </AdminEmpty>
        ) : !rows.length ? (
          <AdminEmpty title="Không tìm thấy tài khoản phù hợp" description="Thử điều chỉnh từ khóa hoặc bộ lọc.">
            <Button className="mt-4" variant="outline" onClick={() => { clearTimeout(timer.current); setParams({}); setText(''); }}>
              Xóa bộ lọc
            </Button>
          </AdminEmpty>
        ) : (
          <>
            <div className="admin-results">
              <div className="admin-table users-table overflow-x-auto">
                <table className="w-full min-w-[760px] text-left text-sm">
                  <caption className="sr-only">Danh sách tài khoản người dùng</caption>
                  <thead className="bg-neutral-50 text-xs text-fg-secondary">
                    <tr>
                      {['Người dùng', 'Vai trò', 'Trạng thái', 'Ngày tham gia', ''].map(label => (
                        <th key={label} scope="col" className="px-5 py-3 font-medium">{label}</th>
                      ))}
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-border">
                    {rows.map(row => (
                      <tr
                        key={row.id}
                        className="cursor-pointer hover:bg-neutral-50"
                        onClick={event => { if (!event.target.closest('button')) open(row, event); }}
                      >
                        <td className="px-5 py-5">
                          <div className="flex items-center gap-3">
                            <Avatar src={row.avatarUrl} name={row.fullName} size="md" />
                            <div className="min-w-0">
                              <p className="text-sm font-semibold break-words">{row.fullName}</p>
                              <p className="mt-1 text-xs text-fg-secondary break-all">{row.email}</p>
                            </div>
                          </div>
                        </td>
                        <td className="px-5 py-5 text-[13px] text-fg-secondary whitespace-nowrap">{USER_ROLES[row.role]}</td>
                        <td className="px-5 py-5 whitespace-nowrap">
                          <AdminStatus label={USER_STATES[row.status]?.[0]} tone={USER_STATES[row.status]?.[1]} />
                        </td>
                        <td className="whitespace-nowrap px-5 py-5 text-xs text-fg-secondary">{formatDateTime(row.createdAt)}</td>
                        <td className="px-5 py-5">
                          <Button variant="ghost" size="sm" className="whitespace-nowrap text-brand-primary-700" onClick={event => open(row, event)}>
                            Xem hồ sơ
                          </Button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <ul className="admin-cards users-cards divide-y divide-border">
                {rows.map(row => (
                  <li key={row.id} className="p-4 space-y-3">
                    <div className="flex items-start gap-3">
                      <Avatar src={row.avatarUrl} name={row.fullName} size="md" />
                      <div className="min-w-0 flex-1">
                        <p className="text-body-reg font-semibold text-fg break-words leading-snug">{row.fullName}</p>
                        <p className="mt-0.5 break-all text-caption text-fg-secondary">{row.email}</p>
                      </div>
                    </div>
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="inline-flex items-center rounded-pill bg-brand-primary-50 px-2.5 py-0.5 text-caption font-medium text-brand-primary-700">
                        {USER_ROLES[row.role] || row.role}
                      </span>
                      <AdminStatus label={USER_STATES[row.status]?.[0]} tone={USER_STATES[row.status]?.[1]} />
                    </div>
                    <p className="text-caption text-fg-secondary">Tham gia {formatDateTime(row.createdAt)}</p>
                    <Button
                      variant="outline"
                      size="md"
                      fullWidth
                      className="border-brand-primary-200 bg-brand-primary-50/50 text-brand-primary-700 hover:bg-brand-primary-50"
                      onClick={event => open(row, event)}
                      iconRight={<Icon name="arrow_forward" size="sm" />}
                    >
                      Xem hồ sơ
                    </Button>
                  </li>
                ))}
              </ul>
            </div>

            <nav aria-label="Phân trang người dùng" className="flex flex-wrap items-center justify-between gap-3 border-t border-border p-4 sm:p-5 text-xs">
              <span>Trang {page}/{list.data.totalPages || 1} · {list.data.totalCount} tài khoản</span>
              <div className="flex gap-2.5 sm:gap-3">
                <Button variant="outline" size="sm" disabled={page <= 1} onClick={() => update({ page: page - 1 }, false)}>Trước</Button>
                <Button variant="outline" size="sm" disabled={!list.data.hasNextPage} onClick={() => update({ page: page + 1 }, false)}>Sau</Button>
              </div>
            </nav>
          </>
        )}
      </section>

      {id && <UserReviewModal key={id} id={id} onClose={close} />}
    </div>
  );
}
