import React, { useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import WorkspacePageHeader from '@/shared/components/layout/WorkspacePageHeader';
import { useAuthStore } from '@/features/auth/store/authStore';
import adminService from '@/features/admin/api/admin.service';
import { formatDateTime } from '@/shared/utils/formatters';
import { TRANSACTION_TYPES, TRANSACTION_STATUSES, TRANSACTION_SORTS, transactionFilters } from '@/features/admin/utils/adminTransactions';
import { TransactionIcon, TransactionStatus } from '@/features/admin/components/TransactionPresentation';
import TransactionReviewDrawer from '@/features/admin/components/TransactionReviewDrawer';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Input, { Field, Select } from '@/shared/components/ui/Input';
import Tabs from '@/shared/components/ui/Tabs';
import Icon from '@/shared/components/ui/Icon';
import Money from '@/shared/components/ui/Money';
import { TableSkeleton } from '@/shared/components/common/Skeleton';

const draftFrom = params => Object.fromEntries(['search', 'status', 'fromDate', 'toDate', 'sort'].map(key => [key, params.get(key) || (key === 'sort' ? 'Newest' : '')]));

function TransactionFilters({ initial, applied, onTypeChange, onApply, onClear }) {
  const [draft, setDraft] = useState(initial);
  const [advancedOpen, setAdvancedOpen] = useState(() => Boolean(initial.status || initial.fromDate || initial.toDate));
  const invalidRange = Boolean(draft.fromDate && draft.toDate && draft.fromDate > draft.toDate);
  const showAdvanced = advancedOpen || invalidRange;
  const advancedCount = [applied.status, applied.fromDate, applied.toDate].filter(Boolean).length;
  const appliedLabels = [
    applied.search && `Từ khóa: “${applied.search}”`,
    applied.type && (TRANSACTION_TYPES[applied.type]?.short || applied.type),
    applied.status && (TRANSACTION_STATUSES[applied.status] || applied.status),
    applied.fromDate && `Từ ${applied.fromDate}`,
    applied.toDate && `Đến ${applied.toDate}`,
    applied.settlementRequired && 'Hoàn tiền cần đối soát',
  ].filter(Boolean);

  return (
    <Card padding="md" variant="outlined" className="sm:p-6">
      <form
        className="space-y-3 sm:space-y-4"
        onSubmit={event => {
          event.preventDefault();
          if (invalidRange) {
            setAdvancedOpen(true);
            requestAnimationFrame(() => document.getElementById('transaction-to')?.focus());
            return;
          }
          onApply(draft);
        }}
      >
        {/* Always-visible search row */}
        <div className="flex flex-col gap-2.5 sm:grid sm:grid-cols-[minmax(0,1fr)_auto] sm:items-end md:grid-cols-3 md:gap-4">
          <div className="md:col-span-2">
            <Field label="Tìm kiếm giao dịch" htmlFor="transaction-search">
              <div className="flex gap-2">
                <Input
                  id="transaction-search"
                  placeholder="Mã giao dịch, học viên, gia sư hoặc gói học"
                  value={draft.search}
                  onChange={event => setDraft({ ...draft, search: event.target.value })}
                />
                <Button type="submit" disabled={invalidRange} className="shrink-0 md:hidden">
                  Tra cứu
                </Button>
              </div>
            </Field>
          </div>
          <div className="hidden md:block">
            <Field label="Trạng thái" htmlFor="transaction-status-desktop">
              <Select
                id="transaction-status-desktop"
                value={draft.status}
                onChange={event => setDraft({ ...draft, status: event.target.value })}
              >
                <option value="">Tất cả trạng thái</option>
                {Object.entries(TRANSACTION_STATUSES).map(([key, label]) => (
                  <option key={key} value={key}>{label}</option>
                ))}
              </Select>
            </Field>
          </div>
        </div>

        {/* Mobile quick row: type select + advanced filter toggle */}
        <div className="flex items-center gap-2 md:hidden">
          <div className="min-w-0 flex-1">
            <Select
              aria-label="Loại giao dịch"
              value={applied.type || 'all'}
              onChange={event => onTypeChange(event.target.value)}
            >
              <option value="all">Tất cả giao dịch</option>
              {Object.entries(TRANSACTION_TYPES).map(([key, value]) => (
                <option key={key} value={key}>{value.short}</option>
              ))}
            </Select>
          </div>
          <Button
            type="button"
            variant={showAdvanced || advancedCount > 0 ? 'secondary' : 'outline'}
            size="md"
            aria-expanded={showAdvanced}
            aria-controls="transaction-advanced-filters"
            onClick={() => setAdvancedOpen(open => !open)}
            icon={<Icon name="tune" size="sm" />}
            className="shrink-0"
          >
            Lọc thêm{advancedCount > 0 ? ` (${advancedCount})` : ''}
          </Button>
        </div>

        {/* Advanced filter controls: always visible on md+, toggled on mobile */}
        <div
          id="transaction-advanced-filters"
          className={showAdvanced ? 'space-y-3 pt-1 md:pt-0' : 'hidden md:block md:space-y-4'}
        >
          <div className="md:hidden">
            <Field label="Trạng thái" htmlFor="transaction-status">
              <Select
                id="transaction-status"
                value={draft.status}
                onChange={event => setDraft({ ...draft, status: event.target.value })}
              >
                <option value="">Tất cả trạng thái</option>
                {Object.entries(TRANSACTION_STATUSES).map(([key, label]) => (
                  <option key={key} value={key}>{label}</option>
                ))}
              </Select>
            </Field>
          </div>

          <div className="grid items-end gap-3 sm:grid-cols-2 xl:grid-cols-4 sm:gap-4">
            <Field label="Từ ngày" htmlFor="transaction-from">
              <Input
                type="date"
                id="transaction-from"
                value={draft.fromDate}
                onChange={event => setDraft({ ...draft, fromDate: event.target.value })}
              />
            </Field>
            <Field
              label="Đến ngày"
              htmlFor="transaction-to"
              error={invalidRange ? 'Ngày kết thúc phải từ ngày bắt đầu trở đi.' : undefined}
            >
              <Input
                type="date"
                id="transaction-to"
                value={draft.toDate}
                min={draft.fromDate || undefined}
                state={invalidRange ? 'error' : 'default'}
                aria-invalid={invalidRange || undefined}
                aria-describedby={invalidRange ? 'transaction-to-error' : undefined}
                onChange={event => setDraft({ ...draft, toDate: event.target.value })}
              />
            </Field>
            <Field label="Sắp xếp" htmlFor="transaction-sort">
              <Select
                id="transaction-sort"
                value={draft.sort}
                onChange={event => setDraft({ ...draft, sort: event.target.value })}
              >
                {Object.entries(TRANSACTION_SORTS).map(([key, label]) => (
                  <option key={key} value={key}>{label}</option>
                ))}
              </Select>
            </Field>
            <div className="flex flex-wrap gap-2">
              <Button type="submit" disabled={invalidRange} icon={<Icon name="search" size="sm" />}>
                Tra cứu
              </Button>
              <Button type="button" variant="ghost" onClick={onClear}>
                Xóa lọc
              </Button>
            </div>
          </div>

          <p className="flex items-center gap-2 text-xs text-fg-secondary">
            <Icon name="schedule" size="xs" />
            Giờ Việt Nam (UTC+7) · Bao gồm cả ngày bắt đầu và ngày kết thúc.
          </p>
        </div>

        {/* Applied conditions summary */}
        {appliedLabels.length > 0 && (
          <div className="flex flex-wrap items-center justify-between gap-2 border-t border-border pt-2.5 text-xs text-fg-secondary">
            <p className="min-w-0 break-words">
              <strong className="text-fg">Đang áp dụng:</strong> {appliedLabels.join(' · ')}
            </p>
            <Button type="button" variant="ghost" size="sm" onClick={onClear}>
              Xóa lọc
            </Button>
          </div>
        )}
      </form>
    </Card>
  );
}

export default function AdminTransactions() {
  const { user } = useAuthStore();
  const [params, navigateParams] = useSearchParams();
  const opener = useRef(null);
  const setParams = (values, options = {}) => navigateParams(values, { flushSync: true, ...options });
  const filters = transactionFilters(params);
  const filterKey = JSON.stringify(filters);
  const requestedPage = Number(params.get('page'));
  const page = Number.isSafeInteger(requestedPage) && requestedPage > 0 ? requestedPage : 1;
  const sort = filters.sort || 'Newest';
  const query = useQuery({
    queryKey: ['admin-transactions', user?.id, filters, page],
    queryFn: () => adminService.getTransactions({ ...filters, pageNumber: page, pageSize: 10 }),
    retry: false,
  });
  const update = patch => setParams(Object.fromEntries(Object.entries({ ...filters, ...patch }).filter(([, value]) => value)));
  const open = (id, event) => {
    if (event?.currentTarget) opener.current = event.currentTarget;
    setParams({ ...Object.fromEntries(params), transactionId: id });
  };
  const close = () => {
    const next = new URLSearchParams(params);
    next.delete('transactionId');
    setParams(next, { replace: true });
    requestAnimationFrame(() => {
      if (opener.current?.isConnected && opener.current.offsetParent !== null) opener.current.focus();
      else document.getElementById('transaction-search')?.focus();
    });
  };
  const hasFilters = Object.entries(filters).some(([key, value]) => key !== 'sort' && value);
  const items = query.data?.items || [];

  return (
    <div className="space-y-4 sm:space-y-6 lg:space-y-8">
      <WorkspacePageHeader title="Giao dịch toàn sàn" description="Theo dõi thanh toán, giải ngân và hoàn tiền." />

      <div className="flex flex-wrap items-center gap-3">
        <Button
          variant={filters.settlementRequired ? 'primary' : 'outline'}
          size="sm"
          onClick={() => update({ settlementRequired: filters.settlementRequired ? '' : 'true', type: 'StudentRefund', status: '' })}
        >
          Hoàn tiền cần đối soát
        </Button>
        {filters.settlementRequired && (
          <span className="text-xs text-fg-secondary">Chỉ hiển thị khoản còn nghĩa vụ đối soát</span>
        )}
      </div>

      <div className="hidden md:block">
        <Tabs
          tabs={[
            { key: 'all', label: 'Tất cả giao dịch' },
            ...Object.entries(TRANSACTION_TYPES).map(([key, value]) => ({
              key,
              label: value.short,
              icon: <Icon name={value.icon} size="sm" />,
            })),
          ]}
          value={filters.type || 'all'}
          onChange={type => update({ type: type === 'all' ? '' : type })}
        />
      </div>

      <TransactionFilters
        key={filterKey}
        initial={draftFrom(params)}
        applied={filters}
        onTypeChange={type => update({ type: type === 'all' ? '' : type })}
        onApply={update}
        onClear={() => setParams({})}
      />

      <Card padding="none" variant="outlined">
        <div className="flex items-center justify-between gap-2 border-b border-border p-4 sm:p-5">
          <div className="min-w-0">
            <h2 className="hidden text-base font-semibold md:block">Danh sách giao dịch</h2>
            <p className="text-xs font-medium text-fg-secondary md:mt-1 md:font-normal">
              {query.isPending
                ? 'Đang tra cứu…'
                : query.isError
                  ? 'Chưa tải được kết quả'
                  : `${(query.data?.totalCount || 0).toLocaleString('vi-VN')} khoản thu, chi${hasFilters ? ' phù hợp' : ''}`}
            </p>
          </div>
          <div className="w-[144px] shrink-0 md:hidden">
            <Select
              aria-label="Sắp xếp nhanh giao dịch"
              value={sort}
              onChange={event => update({ sort: event.target.value })}
              className="h-10 !text-[13px]"
            >
              {Object.entries(TRANSACTION_SORTS).map(([key, label]) => (
                <option key={key} value={key}>{label}</option>
              ))}
            </Select>
          </div>
          <span className="hidden items-center gap-2 text-xs text-fg-secondary md:inline-flex">
            <Icon name="receipt_long" size="sm" />Đối chiếu từng giao dịch
          </span>
        </div>

        {query.isPending ? (
          <div className="p-5"><TableSkeleton rows={5} /></div>
        ) : query.isError ? (
          <div className="p-8">
            <p role="alert" className="text-sm text-fg-secondary">
              Chưa tra cứu được giao dịch. Vui lòng kiểm tra bộ lọc và thử lại.
            </p>
            <Button className="mt-4" variant="outline" onClick={() => query.refetch()}>Thử lại</Button>
          </div>
        ) : !items.length ? (
          <div className="px-5 py-14 text-center">
            <Icon name="receipt_long" size="xl" className="mx-auto mb-4 text-brand-primary-600" />
            <h3 className="font-semibold">Không có giao dịch phù hợp</h3>
            <p className="mt-2 text-sm text-fg-secondary">Thử thay đổi loại giao dịch hoặc khoảng thời gian.</p>
          </div>
        ) : (
          <>
            <div className="admin-results">
              <div className="admin-table transactions-table overflow-x-auto">
                <table className="w-full min-w-[1020px] text-sm">
                  <caption className="sr-only">Giao dịch toàn sàn — mỗi dòng là một khoản thu, chi</caption>
                  <thead className="sticky top-0 z-10 bg-neutral-100 text-left text-xs text-fg-secondary">
                    <tr>
                      <th scope="col" className="px-5 py-4 font-medium" aria-sort={sort === 'Newest' ? 'descending' : sort === 'Oldest' ? 'ascending' : 'none'}>
                        <button
                          type="button"
                          onClick={() => update({ sort: sort === 'Newest' ? 'Oldest' : 'Newest' })}
                          className="inline-flex items-center gap-2 rounded focus-visible:ring-2 focus-visible:ring-brand-primary-500"
                          aria-label="Sắp xếp theo thời gian"
                        >
                          Giao dịch
                          <Icon name={sort === 'Oldest' ? 'keyboard_arrow_up' : 'keyboard_arrow_down'} size="xs" />
                        </button>
                      </th>
                      <th scope="col" className="px-4 py-4 font-medium">Học viên</th>
                      <th scope="col" className="px-4 py-4 font-medium">Gia sư / Gói học</th>
                      <th scope="col" className="px-4 py-4 text-right font-medium" aria-sort={sort === 'AmountDesc' ? 'descending' : sort === 'AmountAsc' ? 'ascending' : 'none'}>
                        <button
                          type="button"
                          onClick={() => update({ sort: sort === 'AmountDesc' ? 'AmountAsc' : 'AmountDesc' })}
                          className="inline-flex items-center gap-2 rounded focus-visible:ring-2 focus-visible:ring-brand-primary-500"
                          aria-label="Sắp xếp theo số tiền"
                        >
                          Số tiền
                          <Icon name={sort === 'AmountAsc' ? 'keyboard_arrow_up' : 'keyboard_arrow_down'} size="xs" />
                        </button>
                      </th>
                      <th scope="col" className="px-4 py-4 font-medium">Trạng thái</th>
                      <th scope="col" className="px-5 py-4 text-right font-medium">Thao tác</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-border">
                    {items.map(item => (
                      <tr
                        key={item.id}
                        onClick={event => { if (!event.target.closest('button, a')) open(item.id, event); }}
                        className="cursor-pointer transition-colors hover:bg-neutral-50"
                      >
                        <td className="px-5 py-3.5">
                          <div className="flex items-start gap-3">
                            <TransactionIcon type={item.type} />
                            <div className="min-w-0">
                              <p className="font-semibold leading-5">{TRANSACTION_TYPES[item.type]?.label || 'Giao dịch'}</p>
                              <p className="mt-1 max-w-[170px] truncate font-mono text-[11px] leading-4 text-fg-secondary" title={item.paymentGatewayRef || item.id}>
                                {item.paymentGatewayRef || item.id}
                              </p>
                              <p className="mt-1 text-xs leading-4 text-fg-secondary">{formatDateTime(item.createdAt)}</p>
                            </div>
                          </div>
                        </td>
                        <td className="min-w-[120px] max-w-[160px] px-4 py-3.5">
                          <p className="font-medium leading-5 break-words">{item.studentName}</p>
                        </td>
                        <td className="min-w-[190px] max-w-[230px] px-4 py-3.5">
                          <p className="font-medium leading-5 break-words">{item.tutorName}</p>
                          <p className="mt-1 line-clamp-2 text-xs leading-5 text-fg-secondary" title={item.serviceTitle || item.subjectName}>
                            {item.serviceTitle || item.subjectName}
                          </p>
                        </td>
                        <td className="px-4 py-3.5 text-right">
                          <Money value={item.grossAmount} className="whitespace-nowrap text-base font-semibold" />
                          {item.type === 'SessionPayoutCredit' && <p className="mt-1 text-xs text-fg-secondary">Trước phí</p>}
                        </td>
                        <td className="max-w-[160px] px-4 py-3.5">
                          <TransactionStatus item={item} />
                        </td>
                        <td className="px-5 py-3.5 text-right">
                          <Button
                            variant="ghost"
                            size="sm"
                            className="whitespace-nowrap text-brand-primary-700"
                            onClick={event => open(item.id, event)}
                            iconRight={<Icon name="chevron_right" size="sm" />}
                          >
                            Xem đối soát
                          </Button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <ul className="admin-cards transactions-cards divide-y divide-border">
                {items.map(item => (
                  <li key={item.id} className="p-4 space-y-3">
                    <div className="flex flex-wrap items-start justify-between gap-2">
                      <div className="flex items-center gap-2.5 min-w-0">
                        <TransactionIcon type={item.type} />
                        <p className="font-semibold text-body-reg text-fg leading-snug break-words">
                          {TRANSACTION_TYPES[item.type]?.label || 'Giao dịch'}
                        </p>
                      </div>
                      <div className="shrink-0">
                        <TransactionStatus item={item} />
                      </div>
                    </div>

                    <div className="space-y-0.5 text-caption text-fg-secondary">
                      <p>{formatDateTime(item.createdAt)}</p>
                      <p className="truncate font-mono text-[12px]" title={item.paymentGatewayRef || item.id}>
                        {item.paymentGatewayRef || item.id}
                      </p>
                    </div>

                    <div className="flex flex-wrap items-baseline gap-2">
                      <Money value={item.grossAmount} className="text-[20px] font-bold text-fg" />
                      {item.type === 'SessionPayoutCredit' && (
                        <span className="text-caption font-medium text-fg-secondary">Trước phí</span>
                      )}
                    </div>

                    <dl className="space-y-1 text-caption">
                      <div className="flex items-start justify-between gap-3">
                        <dt className="shrink-0 text-fg-secondary">Học viên</dt>
                        <dd className="min-w-0 text-right font-medium text-fg break-words">{item.studentName}</dd>
                      </div>
                      <div className="flex items-start justify-between gap-3">
                        <dt className="shrink-0 text-fg-secondary">Gia sư</dt>
                        <dd className="min-w-0 text-right font-medium text-fg break-words">{item.tutorName}</dd>
                      </div>
                      {(item.serviceTitle || item.subjectName) && (
                        <div className="pt-0.5">
                          <dt className="sr-only">Gói học</dt>
                          <dd className="text-fg-secondary break-words leading-relaxed">
                            {item.serviceTitle || item.subjectName}
                          </dd>
                        </div>
                      )}
                    </dl>

                    <Button
                      variant="outline"
                      size="md"
                      fullWidth
                      className="border-brand-primary-200 bg-brand-primary-50/50 text-brand-primary-700 hover:bg-brand-primary-50"
                      onClick={event => open(item.id, event)}
                      iconRight={<Icon name="arrow_forward" size="sm" />}
                    >
                      Xem đối soát
                    </Button>
                  </li>
                ))}
              </ul>
            </div>

            <nav aria-label="Phân trang giao dịch" className="flex flex-wrap items-center justify-between gap-3 border-t border-border p-4 sm:p-5">
              <p className="text-xs text-fg-secondary">
                {(page - 1) * 10 + 1}–{Math.min(page * 10, query.data.totalCount)} / {query.data.totalCount.toLocaleString('vi-VN')} khoản thu, chi
              </p>
              <div className="flex items-center gap-2.5 sm:gap-3">
                <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => setParams({ ...filters, page: page - 1 })}>Trước</Button>
                <span className="text-xs text-fg-secondary">Trang {page}/{query.data.totalPages || 1}</span>
                <Button size="sm" variant="outline" disabled={!query.data.hasNextPage} onClick={() => setParams({ ...filters, page: page + 1 })}>Tiếp</Button>
              </div>
            </nav>
          </>
        )}
      </Card>

      <TransactionReviewDrawer id={params.get('transactionId')} onClose={close} onSelect={open} />
    </div>
  );
}
