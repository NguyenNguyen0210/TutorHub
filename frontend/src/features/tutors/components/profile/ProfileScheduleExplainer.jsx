import React, { useState, useEffect, useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import PropTypes from 'prop-types';
import { Link } from 'react-router-dom';
import dayjs from 'dayjs';
import utc from 'dayjs/plugin/utc';
import timezone from 'dayjs/plugin/timezone';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Callout from '@/shared/components/ui/Callout';
import { tutorService } from '@/features/tutors/api/tutor.service';
import { tutorKeys } from '@/features/tutors/utils/tutorQueries';
import { TEACHING_ZONE } from '@/features/sessions/utils/tutorSchedule';
import { PROFILE_SHIFTS, buildProfileWeekDays, getProfileShiftState } from '@/features/tutors/utils/profileSchedule';
import { SectionShell } from './SectionShell';

dayjs.extend(utc);
dayjs.extend(timezone);

/**
 * ProfileScheduleExplainer — Thời khóa biểu & Lịch nhận lớp của gia sư.
 * Dùng Day.js UTC + Asia/Ho_Chi_Minh và công thức overlap nửa mở [start, end)
 * để nhận diện chính xác cả những buổi học trải qua nhiều ca.
 */
export default function ProfileScheduleExplainer({ tutorId }) {
  const [weekOffset, setWeekOffset] = useState(0);

  useEffect(() => {
    setWeekOffset(0);
  }, [tutorId]);

  const todayKey = dayjs().tz(TEACHING_ZONE).format('YYYY-MM-DD');
  const range = useMemo(() => {
    const todayVn = dayjs.tz(todayKey, TEACHING_ZONE).startOf('day');
    return {
      from: todayVn.utc().toISOString(),
      to: todayVn.add(28, 'day').endOf('day').utc().toISOString(),
    };
  }, [todayKey]);

  const slotsQuery = useQuery({
    queryKey: tutorKeys.busySlots(tutorId, range.from, range.to),
    queryFn: ({ signal }) => tutorService.getTutorBusySlots(tutorId, range, { signal }),
    enabled: Boolean(tutorId),
    retry: false,
  });

  const busySlots = useMemo(
    () => (Array.isArray(slotsQuery.data) ? slotsQuery.data : []),
    [slotsQuery.data],
  );
  const loading = Boolean(tutorId) && slotsQuery.isPending;
  const availabilityUnavailable = slotsQuery.isError
    && (slotsQuery.error?.status === 404 || slotsQuery.error?.kind === 'notFound');
  const error = slotsQuery.isError && !availabilityUnavailable
    ? 'Không thể tải lịch dạy lúc này. Bạn vẫn có thể nhắn tin để trao đổi thời gian học.'
    : null;

  const days = useMemo(() => buildProfileWeekDays(busySlots, weekOffset), [busySlots, weekOffset]);

  const weekLabel = useMemo(() => {
    if (days.length < 7) return '';
    return `${days[0].formattedDate} — ${days[6].formattedDate}`;
  }, [days]);

  return (
    <SectionShell
      id="lich-day"
      title="Lịch dạy & thời khóa biểu"
      icon="calendar_month"
      className="mt-8"
    >
      <Card padding="lg" className="space-y-6 rounded-2xl border border-border shadow-sm">
        {/* Calendar Header with Navigation */}
        <div className="flex flex-col sm:flex-row items-start sm:items-center justify-between gap-3 pb-3 border-b border-border">
          <div>
            <h3 className="text-body-reg font-bold text-slate-900 flex items-center gap-2">
              <span>Lịch nhận lớp trong tuần</span>
              {weekOffset === 0 ? (
                <span className="px-2 py-0.5 rounded-full text-[11px] font-semibold bg-blue-100 text-blue-700">
                  Tuần này
                </span>
              ) : (
                <span className="px-2 py-0.5 rounded-full text-[11px] font-semibold bg-neutral-100 text-fg-muted">
                  +{weekOffset} tuần
                </span>
              )}
            </h3>
            <p className="text-caption text-fg-muted mt-0.5">
              Khung giờ gia sư sẵn sàng nhận lớp và các ca đã có lịch học cố định (giờ Việt Nam UTC+7)
            </p>
          </div>

          <div className="flex items-center gap-2 self-end sm:self-auto">
            <Button
              size="md"
              variant="outline"
              onClick={() => setWeekOffset((prev) => Math.max(0, prev - 1))}
              disabled={weekOffset <= 0}
              aria-label="Tuần trước"
            >
              <Icon name="chevron_left" size="sm" />
            </Button>
            <span className="text-caption font-semibold font-mono text-fg px-2 tabular-nums">
              {weekLabel}
            </span>
            <Button
              size="md"
              variant="outline"
              onClick={() => setWeekOffset((prev) => Math.min(3, prev + 1))}
              disabled={weekOffset >= 3}
              aria-label="Tuần tới"
            >
              <Icon name="chevron_right" size="sm" />
            </Button>
          </div>
        </div>

        {/* 7-Day Grid */}
        {loading ? (
          <div className="grid grid-cols-2 sm:grid-cols-4 md:grid-cols-7 gap-2.5 py-4">
            {Array.from({ length: 7 }).map((_, i) => (
              <div key={i} className="h-32 rounded-xl bg-neutral-100 animate-pulse" />
            ))}
          </div>
        ) : availabilityUnavailable ? (
          <Callout variant="neutral" title="Gia sư chưa công khai lịch bận">
            Hãy nhắn tin trực tiếp để thống nhất khung giờ phù hợp trước khi đăng ký gói học.
          </Callout>
        ) : error ? (
          <Callout
            variant="warning"
            title="Chưa tải được lịch dạy"
            action={
              <Button variant="outline" size="sm" onClick={() => slotsQuery.refetch()} loading={slotsQuery.isFetching}>
                Thử lại
              </Button>
            }
          >
            {error}
          </Callout>
        ) : (
          <div className="grid grid-cols-2 sm:grid-cols-4 md:grid-cols-7 gap-2.5 items-stretch">
            {days.map((day) => (
              <div
                key={day.dayKey}
                className={`p-2.5 rounded-xl border flex flex-col transition-colors ${
                  day.isToday
                    ? 'border-brand-primary-500 bg-brand-primary-50/20 shadow-xs'
                    : 'border-border bg-neutral-50/60'
                }`}
              >
                <div className="flex items-center justify-between pb-1.5 border-b border-border/70 mb-2">
                  <span
                    className={`text-[12px] font-bold ${
                      day.isToday ? 'text-brand-primary-700' : 'text-slate-900'
                    }`}
                  >
                    {day.dayName}
                  </span>
                  <span className="text-[11px] font-mono text-fg-muted tabular-nums">
                    {day.formattedDate}
                  </span>
                </div>

                <div className="flex-1 flex flex-col gap-1.5 justify-between">
                  {PROFILE_SHIFTS.map((shift) => {
                    const state = getProfileShiftState(day.dayKey, day.isPast, day.slots, shift);

                    if (state.status === 'past') {
                      return (
                        <div
                          key={shift.key}
                          className="py-1.5 px-1 rounded-lg bg-neutral-100/70 text-neutral-400 text-[11px] font-medium text-center"
                          title={`Ca ${shift.label}: Đã qua`}
                        >
                          {shift.label}
                        </div>
                      );
                    }

                    if (state.status === 'busy') {
                      return (
                        <div
                          key={shift.key}
                          className="py-1.5 px-1 rounded-lg bg-amber-50 border border-amber-200/90 text-[11px] font-bold text-amber-900 text-center"
                          title={`Ca ${shift.label} (${state.time}): ${state.label}`}
                        >
                          {shift.label}
                        </div>
                      );
                    }

                    return (
                      <div
                        key={shift.key}
                        className="py-1.5 px-1 rounded-lg bg-emerald-50/90 border border-emerald-200/80 text-[11px] font-bold text-emerald-800 text-center transition-colors hover:bg-emerald-100/80"
                        title={`Ca ${shift.label} (${shift.period}): Sẵn sàng nhận lớp`}
                      >
                        {shift.label}
                      </div>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        )}

        {/* Legend and Guidance */}
        {!loading && !error && !availabilityUnavailable && (
          <div className="flex flex-wrap items-center gap-4 text-caption pt-1">
            <div className="flex items-center gap-1.5">
              <span className="w-3 h-3 rounded bg-emerald-100 border border-emerald-300" />
              <span className="text-fg-secondary">Ca trống có thể xếp lịch</span>
            </div>
            <div className="flex items-center gap-1.5">
              <span className="w-3 h-3 rounded bg-amber-100 border border-amber-300" />
              <span className="text-fg-secondary">Ca đã có lịch học</span>
            </div>
            <div className="flex items-center gap-1.5">
              <span className="w-3 h-3 rounded bg-neutral-200 border border-neutral-300" />
              <span className="text-fg-secondary">Ca đã qua</span>
            </div>
          </div>
        )}

        {!availabilityUnavailable && (
          <Callout variant="info" icon={<Icon name="info" size="sm" />}>
            Lịch trên hiển thị các ca đã có ít nhất một buổi học được xác nhận của gia sư. Các khung
            giờ còn lại trong ca hoặc ngoài ca gia sư vẫn có thể sắp xếp linh hoạt theo nhu cầu của bạn.
          </Callout>
        )}

        <div className="pt-1">
          <Button
            as={Link}
            to={`/app/messages?tutorId=${tutorId}`}
            variant="outline"
            fullWidth
            size="md"
            icon={<Icon name="chat" size="sm" />}
            className="bg-white border-blue-600 text-blue-700 hover:bg-blue-50/80 hover:border-blue-700 font-semibold shadow-xs"
          >
            Nhắn tin trao đổi lịch với gia sư
          </Button>
        </div>
      </Card>
    </SectionShell>
  );
}

ProfileScheduleExplainer.propTypes = {
  tutorId: PropTypes.string.isRequired,
};
