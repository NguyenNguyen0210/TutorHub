import { userFacingError } from '@/shared/utils/userFacingError';
import { resolveServiceCover } from '@/features/services/utils/serviceCover';
import { resolveServiceDemoVideo } from '@/features/services/utils/serviceVideoUpload';
import { CoverPreview } from '@/features/services/components/tutor/ServiceCoverPicker';
import React, { useState, useEffect, useCallback, useMemo, useRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router-dom';
import { useAuthStore } from '@/features/auth/store/authStore';
import tutorService from '@/features/tutors/api/tutor.service';
import { discoveryKeys } from '@/features/discovery/utils/marketplaceQueries';
import { tutorKeys } from '@/features/tutors/utils/tutorQueries';
import Money from '@/shared/components/ui/Money';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import { CardSkeleton } from '@/shared/components/common/Skeleton';
import ErrorState from '@/shared/components/common/ErrorState';
import WorkspacePageHeader from '@/shared/components/layout/WorkspacePageHeader';
import { useToast } from '@/shared/components/ui/Toast';
import {
  BasicInfoFields,
  ScopeOutcomeFields,
  TrialFields,
  SubjectFields,
  TagsField,
  PackageTermsFields,
  CurriculumFields,
  FaqFields,
  SectionTitle,
} from '@/features/services/components/tutor/ServiceFormSections';
import {
  createInitialFormState,
  validateWizardStep,
  validateWizardForm,
  collectFaqs,
  buildServicePayload,
  splitLines,
} from '@/features/services/components/tutor/serviceFormUtils';

const STEPS = [
  { id: 1, label: 'Thông tin cơ bản' },
  { id: 2, label: 'Nội dung & mục tiêu' },
  { id: 3, label: 'Gói học & học phí' },
  { id: 4, label: 'Video demo' },
  { id: 5, label: "Xem trước & đăng" },
];

function WizardPreview({ formData, subjects }) {
  const subjectName = subjects.find((s) => s.id === formData.subjectId)?.name || '—';
  const sessions = Array.isArray(formData.sessions) ? formData.sessions : [];
  const audience = splitLines(formData.targetAudienceText);
  const prereqs = splitLines(formData.prerequisitesText);
  const { faqs = [] } = collectFaqs(formData);
  const total = Number(formData.totalSessions) || 0;
  const perSession = total > 0 ? Math.round((Number(formData.price) || 0) / total) : 0;

  return (
    <div className="space-y-5">
      <div className="flex flex-col sm:flex-row gap-4">
        {(formData.coverImageUrl || formData.coverImageFile) && <CoverPreview value={formData.coverImageUrl} file={formData.coverImageFile} className="w-full shrink-0 sm:w-44" />}
        <div className="flex-1 min-w-0">
          <p className="text-caption font-semibold uppercase tracking-[0.12em] text-brand-primary-600">{subjectName}</p>
          <h3 className="text-headline-2 text-fg mt-1">{formData.title || 'Chưa đặt tên'}</h3>
          {formData.shortDescription?.trim() && (
            <p className="text-body-reg text-fg-secondary mt-1">{formData.shortDescription.trim()}</p>
          )}
          <p className="text-[13px] text-fg-secondary mt-2">
            {total} buổi · {formData.sessionDurationMinutes} phút/buổi
          </p>
        </div>
        <div className="sm:text-right shrink-0">
          <p className="text-[20px] font-bold tabular-nums tracking-tight text-fg leading-none">
            <Money value={Number(formData.price) || 0} />
          </p>
          <p className="text-[13px] text-fg-secondary mt-1.5">Gói {total} buổi</p>
          <p className="text-[12px] text-fg-muted tabular-nums">≈ {perSession.toLocaleString('vi-VN')}đ/buổi</p>
        </div>
      </div>

      {formData.description?.trim() && (
        <div>
          <SectionTitle step={2}>Mô tả</SectionTitle>
          <p className="text-body-reg text-fg-secondary whitespace-pre-line mt-2">{formData.description.trim()}</p>
        </div>
      )}

      {(formData.learningScope?.trim() || formData.expectedOutcome?.trim()) && (
        <div className="grid sm:grid-cols-2 gap-3">
          {formData.learningScope?.trim() && (
            <div className="bg-neutral-50 border border-border rounded-brand-md p-3.5">
              <p className="text-caption font-bold text-fg">Phạm vi kiến thức</p>
              <p className="text-body-reg text-fg-secondary mt-1">{formData.learningScope.trim()}</p>
            </div>
          )}
          {formData.expectedOutcome?.trim() && (
            <div className="bg-neutral-50 border border-border rounded-brand-md p-3.5">
              <p className="text-caption font-bold text-fg">Cam kết đầu ra</p>
              <p className="text-body-reg text-fg-secondary mt-1">{formData.expectedOutcome.trim()}</p>
            </div>
          )}
        </div>
      )}

      {sessions.length > 0 && (
        <div>
          <SectionTitle step={3}>Lộ trình {sessions.length} buổi</SectionTitle>
          <ol className="mt-2 space-y-2">
            {sessions.map((s, i) => (
              <li key={i} className="flex items-start gap-3 text-body-reg">
                <span className="w-6 h-6 rounded-full bg-brand-primary-50 text-brand-primary-700 flex items-center justify-center text-caption font-bold shrink-0 mt-0.5">
                  {i + 1}
                </span>
                <div className="min-w-0">
                  <p className="font-semibold text-fg">{(s.title || '').trim() || `Buổi ${i + 1}`}</p>
                  {s.description?.trim() && <p className="text-fg-secondary">{s.description.trim()}</p>}
                </div>
              </li>
            ))}
          </ol>
        </div>
      )}

      {(audience.length > 0 || prereqs.length > 0) && (
        <div className="grid sm:grid-cols-2 gap-3">
          {audience.length > 0 && (
            <div>
              <p className="text-caption font-bold text-fg mb-1.5">Đối tượng phù hợp</p>
              <ul className="list-disc pl-5 space-y-1 text-body-reg text-fg-secondary">
                {audience.map((a, i) => <li key={i}>{a}</li>)}
              </ul>
            </div>
          )}
          {prereqs.length > 0 && (
            <div>
              <p className="text-caption font-bold text-fg mb-1.5">Điều kiện tiên quyết</p>
              <ul className="list-disc pl-5 space-y-1 text-body-reg text-fg-secondary">
                {prereqs.map((p, i) => <li key={i}>{p}</li>)}
              </ul>
            </div>
          )}
        </div>
      )}

      {faqs.length > 0 && (
        <div>
          <p className="text-caption font-bold text-fg mb-1.5">Câu hỏi thường gặp ({faqs.length})</p>
          <div className="space-y-2">
            {faqs.map((f, i) => (
              <div key={i} className="border border-border rounded-brand-md p-3">
                <p className="text-body-reg font-semibold text-fg">{f.question}</p>
                <p className="text-body-reg text-fg-secondary mt-0.5">{f.answer}</p>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

export default function ServiceCreateWizard() {
  const toast = useToast();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);

  const [step, setStep] = useState(1);
  const coverUpload = useRef(null);
  const videoUpload = useRef(null);
  const submitLock = useRef(false);
  const [formData, setFormData] = useState(() => createInitialFormState());
  const [submitting, setSubmitting] = useState(false);
  const [videoPercent, setVideoPercent] = useState(null);
  const [reached, setReached] = useState(1);
  const [issue, setIssue] = useState(null);
  const [focusTick, setFocusTick] = useState(0);
  const [submitError, setSubmitError] = useState('');

  const subjectsQuery = useQuery({
    queryKey: discoveryKeys.subjects({}),
    queryFn: ({ signal }) => tutorService.getSubjects({}, { signal }),
    staleTime: 5 * 60 * 1000,
    retry: false,
  });

  const subjects = useMemo(
    () => (Array.isArray(subjectsQuery.data) ? subjectsQuery.data : []),
    [subjectsQuery.data],
  );
  const loading = subjectsQuery.isPending;
  const loadError = !subjectsQuery.data ? subjectsQuery.error : null;

  useEffect(() => {
    document.title = "Tạo gói học mới";
  }, []);

  useEffect(() => {
    if (!subjects.length) return;
    setFormData((prev) => (prev.subjectId ? prev : { ...prev, subjectId: subjects[0]?.id || '' }));
  }, [subjects]);

  const handleFieldChange = useCallback((field, value) => {
    setSubmitError('');
    setFormData((prev) => ({ ...prev, [field]: value }));
  }, []);

  const displayedIssue = useMemo(() => {
    if (!issue) return null;
    const recheck = issue.fromFinal ? validateWizardForm(formData) : validateWizardStep(issue.step, formData);
    if (!recheck || recheck.fieldId !== issue.fieldId) return null;
    return recheck;
  }, [issue, formData]);

  useEffect(() => {
    if (!issue?.fieldId || issue.step !== step || !focusTick) return undefined;
    const frame = requestAnimationFrame(() => {
      const target = document.getElementById(issue.fieldId);
      if (!target) return;
      target.scrollIntoView({ block: 'center', behavior: 'auto' });
      target.focus({ preventScroll: true });
    });
    return () => cancelAnimationFrame(frame);
  }, [issue?.fieldId, issue?.step, step, focusTick]);

  const jumpToIssue = (targetIssue, fromFinal = false) => {
    if (!targetIssue) return;
    setStep(targetIssue.step);
    setIssue({ ...targetIssue, fromFinal });
    setFocusTick((n) => n + 1);
  };

  const goNext = () => {
    const err = validateWizardStep(step, formData);
    if (err) {
      jumpToIssue(err, false);
      return;
    }
    setIssue(null);
    const next = Math.min(step + 1, STEPS.length);
    setStep(next);
    setReached((r) => Math.max(r, next));
    window.scrollTo({ top: 0, behavior: 'smooth' });
  };

  const goBack = () => {
    setIssue(null);
    setSubmitError('');
    setStep((s) => Math.max(s - 1, 1));
    window.scrollTo({ top: 0, behavior: 'smooth' });
  };

  const submit = async (publishAfterCreate) => {
    if (submitLock.current) return;
    const err = validateWizardForm(formData);
    if (err) {
      jumpToIssue(err, true);
      return;
    }
    try {
      submitLock.current = true;
      setSubmitting(true);
      setSubmitError('');
      setVideoPercent(formData.trialVideoFile ? 0 : null);
      const coverImageUrl = await resolveServiceCover(formData, coverUpload);
      const trialVideoUrl = await resolveServiceDemoVideo(formData, videoUpload, setVideoPercent);
      const payload = buildServicePayload({ ...formData, coverImageUrl, trialVideoUrl }, { mode: 'create' });
      const ownerId = userId;
      const created = await tutorService.createService(payload);
      if (publishAfterCreate && created?.id) {
        await tutorService.publishService(created.id);
        toast.success("Đã đăng gói học. Học viên có thể xem và đăng ký.");
      } else {
        toast.success("Đã lưu bản nháp gói học. Bạn có thể kiểm tra nội dung trước khi đăng.");
      }
      const currentUserId = useAuthStore.getState().user?.id ?? useAuthStore.getState().user?.userId ?? null;
      if (ownerId && currentUserId === ownerId) {
        await queryClient.invalidateQueries({ queryKey: tutorKeys.myServices(ownerId) });
      }
      navigate('/tutor/services');
    } catch (e) {
      setSubmitError(userFacingError(e, "Chưa lưu được gói học. Vui lòng thử lại. Nội dung đang nhập vẫn được giữ."));
    } finally {
      submitLock.current = false;
      setSubmitting(false);
      setVideoPercent(null);
    }
  };

  if (loading) {
    return (
      <div className="max-w-[880px] mx-auto space-y-5">
        <CardSkeleton count={2} />
      </div>
    );
  }

  if (loadError) {
    return (
      <div className="max-w-[880px] mx-auto">
        <ErrorState
          error={loadError}
          title="Không thể tải dữ liệu tạo gói học"
          onRetry={() => subjectsQuery.refetch()}
        />
      </div>
    );
  }

  const finalIssue = step === STEPS.length ? validateWizardForm(formData) : null;
  const stepIssue = displayedIssue?.step === step ? displayedIssue : null;

  return (
    <div className="max-w-[880px] mx-auto space-y-6 lg:space-y-8">
      {/* Header */}
      <div>
        <Link
          to="/tutor/services"
          className="inline-flex items-center gap-1.5 text-caption font-medium text-fg-secondary hover:text-brand-primary-600 transition-colors"
        >
          <Icon name="arrow_back" size="xs" />
          Quay lại gói học của tôi
        </Link>
        <div className="mt-4"><WorkspacePageHeader title="Tạo gói học" /></div>
        <p className="text-body-reg text-fg-secondary mt-1">
          Hoàn thành {STEPS.length} bước để thiết kế gói học của bạn.
        </p>
      </div>

      {/* Stepper */}
      <ol className="flex items-center gap-1 sm:gap-2" aria-label="Tiến trình tạo gói học">
        {STEPS.map((s, i) => {
          const current = s.id === step;
          const reachable = s.id <= reached && !submitting;
          return (
            <li key={s.id} className="flex-1 min-w-0">
              <button
                type="button"
                disabled={!reachable}
                onClick={() => {
                  if (!reachable) return;
                  setIssue(null);
                  setSubmitError('');
                  setStep(s.id);
                }}
                aria-current={current ? 'step' : undefined}
                className="w-full text-left group cursor-pointer disabled:cursor-default"
              >
                <span
                  className={`block h-1 rounded-full transition-colors ${
                    s.id < step ? 'bg-brand-primary-500' : current ? 'bg-brand-primary-500' : 'bg-neutral-200'
                  }`}
                  aria-hidden="true"
                />
                <span className={`mt-1.5 hidden sm:flex items-center gap-1.5 text-caption font-medium truncate ${
                  current ? 'text-brand-primary-700' : s.id < step ? 'text-fg' : 'text-fg-muted'
                }`}>
                  <span className={`w-5 h-5 rounded-full flex items-center justify-center text-[11px] font-bold shrink-0 ${
                    s.id < step
                      ? 'bg-brand-primary-500 text-white'
                      : current
                        ? 'bg-brand-primary-100 text-brand-primary-700'
                        : 'bg-neutral-100 text-fg-muted'
                  }`}>
                    {s.id < step ? <Icon name="check" size="xs" /> : s.id}
                  </span>
                  <span className="truncate">{s.label}</span>
                </span>
                <span className={`mt-1 block sm:hidden text-center text-[11px] font-bold ${current ? 'text-brand-primary-700' : 'text-fg-muted'}`}>
                  {s.id}/{STEPS.length}
                </span>
              </button>
              {i < STEPS.length - 1 && <span className="sr-only">, tiếp theo: </span>}
            </li>
          );
        })}
      </ol>

      {/* Step body */}
      <div className="bg-surface border border-border rounded-2xl p-5 sm:p-6">
        {step === 1 && (
          <section className="space-y-4" aria-label="Thông tin cơ bản">
            <SectionTitle step={1}>Thông tin cơ bản</SectionTitle>
            <SubjectFields formData={formData} onFieldChange={handleFieldChange} subjects={subjects} editingService={null} showTags={false} issue={stepIssue} />
            <BasicInfoFields formData={formData} onFieldChange={handleFieldChange} issue={stepIssue} />
            <TagsField formData={formData} onFieldChange={handleFieldChange} issue={stepIssue} />
          </section>
        )}

        {step === 2 && (
          <section className="space-y-4" aria-label="Nội dung và mục tiêu">
            <SectionTitle step={2}>Nội dung &amp; mục tiêu</SectionTitle>
            <ScopeOutcomeFields formData={formData} onFieldChange={handleFieldChange} />
            <CurriculumFields formData={formData} onFieldChange={handleFieldChange} step={2} issue={stepIssue} />
            <FaqFields formData={formData} onFieldChange={handleFieldChange} issue={stepIssue} />
          </section>
        )}

        {step === 3 && (
          <section className="space-y-4" aria-label="Gói học và học phí">
            <SectionTitle step={3}>Gói học &amp; học phí</SectionTitle>
            <PackageTermsFields formData={formData} onFieldChange={handleFieldChange} locked={false} issue={stepIssue} />
          </section>
        )}

        {step === 4 && (
          <section className="space-y-4" aria-label="Video demo gói học">
            <SectionTitle step={4}>Video demo</SectionTitle>
            <p className="text-caption text-fg-secondary">
              Tải lên video MP4 giới thiệu gói học để học viên tin tưởng hơn trước khi đăng ký. Không bắt buộc.
            </p>
            <TrialFields formData={formData} onFieldChange={handleFieldChange} disabled={submitting} />
            {stepIssue?.fieldId === 'service-demo-video' && (
              <p id="service-demo-video-error" role="alert" className="text-body-reg font-medium text-danger-strong">
                {stepIssue.message}
              </p>
            )}
          </section>
        )}

        {step === 5 && (
          <section className="space-y-4" aria-label="Xem trước và đăng">
            <SectionTitle step={5}>Xem trước & đăng</SectionTitle>
            <p className="text-caption text-fg-secondary">
              Đây là cách học viên sẽ thấy gói học của bạn trên sàn giao dịch.
            </p>
            <WizardPreview formData={formData} subjects={subjects} />
            {finalIssue && (
              <div className="flex flex-wrap items-center justify-between gap-3 p-3.5 bg-danger-subtle border border-danger/25 text-danger-strong rounded-brand-md text-body-reg" role="alert">
                <p className="min-w-0 flex-1">
                  <strong>Chưa thể đăng:</strong> {finalIssue.message}
                </p>
                {finalIssue.step && (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => jumpToIssue(finalIssue, true)}
                  >
                    Sửa ở bước {finalIssue.step}
                  </Button>
                )}
              </div>
            )}
            {submitError && (
              <div className="p-3.5 bg-danger-subtle border border-danger/25 text-danger-strong rounded-brand-md text-body-reg" role="alert">
                {submitError}
              </div>
            )}
          </section>
        )}

        {videoPercent !== null && (
          <p role="status" aria-live="polite" className="mt-4 text-caption text-fg-secondary">
            Đang tải video demo… {videoPercent}%
          </p>
        )}

        {/* Nav */}
        <div className="mt-6 pt-4 border-t border-border flex items-center justify-between gap-3">
          <Button
            variant="ghost"
            size="md"
            onClick={goBack}
            disabled={step === 1 || submitting}
            icon={<Icon name="arrow_back" size="xs" />}
          >
            Quay lại
          </Button>
          {step < STEPS.length ? (
            <Button variant="primary" size="md" onClick={goNext} iconRight={<Icon name="arrow_forward" size="xs" />}>
              Tiếp tục
            </Button>
          ) : (
            <div className="flex items-center gap-2">
              <Button variant="outline" size="md" onClick={() => submit(false)} loading={submitting} disabled={Boolean(finalIssue)}>
                Lưu bản nháp
              </Button>
              <Button
                variant="primary"
                size="md"
                onClick={() => submit(true)}
                loading={submitting}
                disabled={Boolean(finalIssue)}
                icon={<Icon name="rocket_launch" size="xs" />}
              >
                Đăng ngay
              </Button>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
