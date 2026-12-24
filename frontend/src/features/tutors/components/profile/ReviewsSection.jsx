import React, { useMemo } from 'react';
import { useInfiniteQuery, useQueryClient } from '@tanstack/react-query';
import ReportAction from '@/features/reports/components/ReportAction';
import ModerationAction from '@/features/admin/components/ModerationAction';
import PropTypes from 'prop-types';
import Card from '@/shared/components/ui/Card';
import Avatar from '@/shared/components/ui/Avatar';
import Button from '@/shared/components/ui/Button';
import Callout from '@/shared/components/ui/Callout';
import Icon from '@/shared/components/ui/Icon';
import { formatDateTime } from '@/shared/utils/formatters';
import { SectionShell } from './SectionShell';
import tutorService from '@/features/tutors/api/tutor.service';
import {
  TUTOR_REVIEWS_PAGE_SIZE,
  invalidateTutorReviewModeration,
  tutorKeys,
} from '@/features/tutors/utils/tutorQueries';

function Stars({ rating = 0, className = '' }) {
  const rounded = Math.round(Number(rating) || 0);
  return (
    <span className={`inline-flex items-center gap-0.5 ${className}`}>
      {Array.from({ length: 5 }).map((_, i) => (
        <Icon
          key={i}
          name="star"
          size="xs"
          filled={i < rounded}
          className={i < rounded ? 'text-amber-400' : 'text-neutral-200'}
        />
      ))}
    </span>
  );
}

Stars.propTypes = { rating: PropTypes.number, className: PropTypes.string };

/**
 * ReviewsSection — Khu vực đánh giá từ học viên.
 * Đã đồng bộ số lượng đánh giá trên từng thanh sao, bổ sung nút Xem thêm,
 * chuyển icon phản hồi sang Reply và chuẩn hóa nội dung mẫu về Tiếng Anh.
 */
export default function ReviewsSection({ tutor, onModerated }) {
  const queryClient = useQueryClient();
  const tutorId = tutor?.id ?? null;

  const reviewsQuery = useInfiniteQuery({
    queryKey: tutorKeys.reviews(tutorId, TUTOR_REVIEWS_PAGE_SIZE),
    queryFn: ({ pageParam, signal }) =>
      tutorService.getTutorReviews(tutorId, pageParam, TUTOR_REVIEWS_PAGE_SIZE, { signal }),
    initialPageParam: 1,
    getNextPageParam: (lastPage) =>
      lastPage?.hasNextPage ? (Number(lastPage.pageNumber) || 1) + 1 : undefined,
    enabled: Boolean(tutorId),
    retry: false,
  });

  const items = useMemo(() => {
    const pages = reviewsQuery.data?.pages ?? [];
    const seen = new Set();
    const list = [];
    for (const page of pages) {
      for (const review of page?.items ?? []) {
        if (!review?.id || seen.has(review.id)) continue;
        seen.add(review.id);
        list.push(review);
      }
    }
    return list;
  }, [reviewsQuery.data]);

  const totalFromPages = reviewsQuery.data?.pages?.[0]?.totalCount;
  const totalReviews = Number(tutor.totalReviews) || Number(totalFromPages) || 0;
  const ratingValue = Number(tutor.ratingAvg) || 0;
  const distribution = tutor.ratingDistribution || [0, 0, 0, 0, 0];
  const loaded = items.length;
  const initialLoading = Boolean(tutorId) && reviewsQuery.isPending;
  const initialError = reviewsQuery.isError && loaded === 0;
  const loadMoreError = reviewsQuery.isFetchNextPageError || (reviewsQuery.isError && loaded > 0);
  const canLoadMore = Boolean(reviewsQuery.hasNextPage && !reviewsQuery.isFetchingNextPage);

  const handleLoadMore = () => {
    if (!canLoadMore) return;
    void reviewsQuery.fetchNextPage();
  };

  const handleModerated = async () => {
    await invalidateTutorReviewModeration(queryClient, tutorId);
    onModerated?.();
  };

  return (
    <SectionShell id="danh-gia" title="Đánh giá từ học viên" icon="star" className="mt-8">
      <Card padding="lg" className="space-y-6 rounded-2xl border border-border shadow-sm">
        {initialLoading ? (
          <div role="status" aria-label="Đang tải đánh giá" className="space-y-3 py-4">
            <div className="h-20 rounded-xl bg-neutral-100 motion-safe:animate-pulse" />
            <div className="h-24 rounded-xl bg-neutral-100 motion-safe:animate-pulse" />
          </div>
        ) : initialError ? (
          <Callout
            variant="warning"
            title="Không tải được danh sách đánh giá"
            action={
              <Button variant="outline" size="sm" onClick={() => reviewsQuery.refetch()} loading={reviewsQuery.isFetching}>
                Thử lại
              </Button>
            }
          >
            Không tải được danh sách đánh giá. Các thông tin khác vẫn hiển thị đầy đủ.
          </Callout>
        ) : items.length === 0 && totalReviews === 0 ? (
          <div className="py-8 text-center">
            <Icon name="chat" size="md" className="mx-auto text-neutral-300 mb-2" />
            <p className="text-caption text-fg-muted m-0">
              Gia sư chưa có đánh giá nào từ học viên.
            </p>
          </div>
        ) : (
          <>
            {/* Tóm tắt: điểm trung bình + phân bố sao */}
            <div className="grid sm:grid-cols-[auto_1fr] gap-6 items-center pb-5 border-b border-border">
              <div className="text-center sm:text-left">
                <p className="text-headline-page leading-none font-extrabold text-slate-900 tabular-nums">
                  {ratingValue.toFixed(1)}
                </p>
                <div className="mt-2">
                  <Stars rating={ratingValue} />
                </div>
                <p className="text-[12px] text-fg-muted mt-1.5 tabular-nums font-medium">
                  {totalReviews > 0 ? `${totalReviews} đánh giá` : `${loaded} đánh giá`}
                </p>
              </div>

              <ul className="space-y-2">
                {[5, 4, 3, 2, 1].map((star) => {
                  const count = distribution[star - 1] || 0;
                  const totalCountForBar = totalReviews > 0 ? totalReviews : loaded;
                  const pct = totalCountForBar > 0 ? Math.round((count / totalCountForBar) * 100) : 0;

                  return (
                    <li key={star} className="flex items-center gap-2.5">
                      <span className="text-[12px] text-fg-secondary tabular-nums w-6 shrink-0 font-medium">
                        {star}★
                      </span>
                      <span
                        className="flex-1 h-2 rounded-full bg-neutral-100 overflow-hidden"
                        role="img"
                        aria-label={`${star} sao: ${count} đánh giá`}
                      >
                        <span
                          className="block h-full rounded-full bg-amber-400 transition-all duration-300"
                          style={{ width: `${pct}%` }}
                        />
                      </span>
                      <span className="text-[12px] text-fg-muted tabular-nums w-8 text-right shrink-0 font-medium">
                        {count}
                      </span>
                    </li>
                  );
                })}
              </ul>
            </div>

            {/* Danh sách các đánh giá */}
            <ul className="space-y-4">
              {items.map((review) => {
                const comment = review.comment || '';
                const reply = review.tutorReply || null;
                const courseBadge = review.serviceTitle || null;

                return (
                  <li
                    key={review.id}
                    className="p-4 rounded-xl bg-neutral-50/70 border border-border space-y-3"
                  >
                    <div className="flex items-start justify-between gap-3">
                      <div className="flex items-center gap-3 min-w-0">
                        <Avatar
                          src={review.studentAvatarUrl}
                          name={review.studentName}
                          size="md"
                          className="shrink-0"
                        />
                        <div className="min-w-0">
                          <div className="flex items-center gap-2 flex-wrap">
                            <span className="text-body-reg font-semibold text-slate-900">
                              {review.studentName}
                            </span>
                            <span className="text-[10px] text-success-strong bg-success-subtle border border-success/20 px-1.5 py-0.5 rounded font-semibold whitespace-nowrap">
                              Đã hoàn thành khóa học
                            </span>
                            {courseBadge && (
                              <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-semibold bg-white text-neutral-700 border border-neutral-200/90 shadow-xs">
                                <Icon name="local_library" size="xs" className="w-3 h-3 text-brand-primary-600" />
                                <span>{courseBadge}</span>
                              </span>
                            )}
                          </div>
                          <span className="text-[12px] text-fg-muted">
                            {formatDateTime(review.createdAt, 'DD/MM/YYYY')}
                          </span>
                        </div>
                      </div>

                      <div role="img" aria-label={`Đánh giá ${review.rating} trên 5 sao`}>
                        <Stars rating={review.rating} />
                      </div>
                    </div>

                    {comment && (
                      <p className="text-caption text-fg-secondary leading-relaxed m-0">
                        {comment}
                      </p>
                    )}

                    {/* Phản hồi từ gia sư với icon reply */}
                    <ReportAction type="review" targetId={review.id} />
                    <ModerationAction type="review" targetId={review.id} onSaved={handleModerated} />
                    {reply && (
                      <div className="p-3.5 rounded-xl bg-surface border border-blue-100/90 text-caption text-fg-secondary ml-3 sm:ml-4 space-y-1.5 shadow-[0_1px_2px_rgba(0,0,0,0.02)]">
                        <p className="flex items-center gap-1.5 text-blue-800 font-semibold text-[12px] m-0">
                          <Icon name="reply" size="xs" className="text-blue-600" />
                          <span>Phản hồi từ gia sư {tutor.fullName || ''}:</span>
                        </p>
                        <p className="text-fg-secondary leading-relaxed m-0">{reply}</p>
                      </div>
                    )}
                  </li>
                );
              })}
            </ul>

            {/* Dòng trạng thái + Nút Xem thêm đánh giá */}
            {(reviewsQuery.hasNextPage || loadMoreError) && (
              <div className="pt-2 text-center space-y-2.5 border-t border-border/60">
                <p className="text-caption text-fg-muted m-0">
                  Đang hiển thị {loaded} trong {Math.max(totalReviews, loaded)} đánh giá.
                </p>
                {loadMoreError && (
                  <p role="alert" className="text-caption text-danger-strong m-0">
                    Chưa tải thêm được đánh giá. Các đánh giá đã hiển thị vẫn được giữ nguyên.
                  </p>
                )}
                {reviewsQuery.hasNextPage && (
                  <Button
                    variant="outline"
                    size="sm"
                    onClick={handleLoadMore}
                    loading={reviewsQuery.isFetchingNextPage}
                    disabled={!canLoadMore}
                    icon={!reviewsQuery.isFetchingNextPage && <Icon name="expand_more" size="xs" />}
                    className="font-medium text-[13px] px-4 shadow-xs"
                  >
                    {loadMoreError ? 'Thử tải thêm đánh giá' : 'Xem thêm đánh giá'}
                  </Button>
                )}
              </div>
            )}
          </>
        )}
      </Card>
    </SectionShell>
  );
}

ReviewsSection.propTypes = {
  onModerated: PropTypes.func,
  tutor: PropTypes.shape({
    id: PropTypes.string,
    fullName: PropTypes.string,
    ratingAvg: PropTypes.number,
    totalReviews: PropTypes.number,
    ratingDistribution: PropTypes.arrayOf(PropTypes.number),
  }).isRequired,
};
