import ServiceCoverPicker from './ServiceCoverPicker';
import ServiceDemoVideoPicker from './ServiceDemoVideoPicker';
import React, { useRef, useState } from 'react';
import PropTypes from 'prop-types';
import { cn } from '@/shared/lib/cn';
import Input, { Textarea, Select, Field } from '@/shared/components/ui/Input';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import {
  SHORT_DESCRIPTION_MAX,
  DESCRIPTION_MAX,
  TAGS_MAX,
  AUDIENCE_MAX,
  FAQ_MAX,
  EMPTY_SESSION,
  EMPTY_FAQ,
} from './serviceFormUtils';

export function SectionTitle({ step, children }) {
  return (
    <h3 className="flex items-center gap-2 text-body-reg font-bold text-fg">
      <span
        aria-hidden="true"
        className="w-6 h-6 rounded-full bg-brand-primary-100 text-brand-primary-700 flex items-center justify-center text-caption font-bold shrink-0"
      >
        {step}
      </span>
      {children}
    </h3>
  );
}

SectionTitle.propTypes = {
  step: PropTypes.number.isRequired,
  children: PropTypes.node.isRequired,
};

function SuffixInput({ suffix, id, state = 'default', ...rest }) {
  return (
    <div className="flex">
      <Input id={id} state={state} {...rest} className="rounded-r-none border-r-0" />
      <span
        aria-hidden="true"
        className={cn(
          'inline-flex items-center px-3 rounded-r-brand-md border bg-neutral-50 text-caption text-fg-secondary shrink-0',
          state === 'error' ? 'border-danger-strong' : 'border-control'
        )}
      >
        {suffix}
      </span>
    </div>
  );
}

SuffixInput.propTypes = {
  suffix: PropTypes.string.isRequired,
  id: PropTypes.string.isRequired,
  state: PropTypes.oneOf(['default', 'error']),
};

const issueShape = PropTypes.shape({
  step: PropTypes.number,
  fieldId: PropTypes.string,
  message: PropTypes.string,
});

const formDataShape = PropTypes.shape({
  subjectId: PropTypes.string,
  title: PropTypes.string,
  shortDescription: PropTypes.string,
  description: PropTypes.string,
  learningScope: PropTypes.string,
  expectedOutcome: PropTypes.string,
  totalSessions: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  sessionDurationMinutes: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  price: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  trialLessonUrl: PropTypes.string,
  trialVideoUrl: PropTypes.string,
  trialVideoFile: PropTypes.object,
  tags: PropTypes.string,
  coverImageUrl: PropTypes.string,
  sessions: PropTypes.array,
  targetAudienceText: PropTypes.string,
  prerequisitesText: PropTypes.string,
  faqs: PropTypes.array,
});

/* ── Basic info: title, short description, rich description, cover ── */
export function BasicInfoFields({ formData, onFieldChange, locked = false, readOnlyLocked = false, hideCover = false, descriptionMax = DESCRIPTION_MAX, issue = null }) {
  const description = formData.description || '';
  const shortDescription = formData.shortDescription || '';
  const titleError = issue?.fieldId === 'service-title' ? issue.message : undefined;
  const shortError = issue?.fieldId === 'service-short' ? issue.message : undefined;
  const descError = issue?.fieldId === 'service-desc' ? issue.message : undefined;

  // Minimal markdown toolbar: wrap selection (or a placeholder word) at cursor.
  const descRef = useRef(null);
  const insertMarkdown = (kind) => {
    const el = descRef.current;
    const start = el?.selectionStart ?? description.length;
    const end = el?.selectionEnd ?? description.length;
    const selected = description.slice(start, end);
    let next;
    let caretOffset;
    if (kind === 'bold') {
      const word = selected || 'văn bản';
      next = `${description.slice(0, start)}**${word}**${description.slice(end)}`;
      caretOffset = [start + 2, start + 2 + word.length];
    } else if (kind === 'italic') {
      const word = selected || 'văn bản';
      next = `${description.slice(0, start)}*${word}*${description.slice(end)}`;
      caretOffset = [start + 1, start + 1 + word.length];
    } else {
      const block = selected || 'Mục mới';
      const listed = block
        .split('\n')
        .map((line) => `- ${line}`)
        .join('\n');
      next = `${description.slice(0, start)}${listed}${description.slice(end)}`;
      caretOffset = [start, start + listed.length];
    }
    onFieldChange('description', next);
    requestAnimationFrame(() => {
      if (!el) return;
      el.focus();
      el.setSelectionRange(caretOffset[0], caretOffset[1]);
    });
  };

  return (
    <>
      <Field label="Tên gói học" htmlFor="service-title" required error={titleError}>
        <Input
          id="service-title"
          maxLength={200}
          placeholder="Ví dụ: Luyện thi IELTS 6.5+ (4 kỹ năng)"
          value={formData.title}
          onChange={(e) => onFieldChange('title', e.target.value)}
          state={titleError ? 'error' : 'default'}
          aria-invalid={titleError ? true : undefined}
          aria-describedby={titleError ? 'service-title-error' : undefined}
          required
        />
      </Field>

      {locked && readOnlyLocked ? <div className="space-y-2"><p className="text-body-reg font-medium text-fg">Mô tả ngắn · Chỉ đọc</p><p className="rounded-xl bg-neutral-50 p-3 text-body-reg leading-relaxed text-fg-secondary">{shortDescription || 'Chưa có mô tả ngắn.'}</p></div> : <Field label="Mô tả ngắn" htmlFor="service-short" error={shortError}>
        <Input
          id="service-short"
          disabled={locked}
          maxLength={SHORT_DESCRIPTION_MAX}
          placeholder="Tóm tắt gói học trong một câu ngắn…"
          value={formData.shortDescription}
          onChange={(e) => onFieldChange('shortDescription', e.target.value)}
          state={shortError ? 'error' : 'default'}
          aria-invalid={shortError ? true : undefined}
          aria-describedby={shortError ? 'service-short-error service-short-count' : 'service-short-count'}
        />
        <p id="service-short-count" className="text-right text-caption text-fg-secondary mt-1">
          {shortDescription.length}/{SHORT_DESCRIPTION_MAX}
        </p>
      </Field>}

      <Field
        label="Mô tả chi tiết"
        htmlFor="service-desc"
        required
        error={descError}
        hint="Giới thiệu lộ trình, phương pháp giảng dạy và đối tượng phù hợp (tối thiểu 20 ký tự)."
      >
        <div
          className="flex items-center gap-1 mb-1.5"
          role="toolbar"
          aria-label="Định dạng mô tả"
        >
          <Button
            type="button"
            variant="ghost"
            size="sm"
            aria-label="In đậm"
            title="In đậm"
            onClick={() => insertMarkdown('bold')}
          >
            <strong>B</strong>
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            aria-label="In nghiêng"
            title="In nghiêng"
            onClick={() => insertMarkdown('italic')}
          >
            <em>I</em>
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            aria-label="Danh sách gạch đầu dòng"
            title="Danh sách gạch đầu dòng"
            onClick={() => insertMarkdown('list')}
          >
            <Icon name="list" size="sm" />
          </Button>
        </div>
        <Textarea
          id="service-desc"
          ref={descRef}
          rows={5}
          maxLength={descriptionMax}
          state={descError ? 'error' : 'default'}
          aria-invalid={descError ? true : undefined}
          aria-describedby={descError ? 'service-desc-error service-desc-count' : 'service-desc-hint service-desc-count'}
          placeholder="Mô tả chi tiết về nội dung, phương pháp giảng dạy, đối tượng phù hợp..."
          value={description}
          onChange={(e) => onFieldChange('description', e.target.value)}
          required
        />
        <p id="service-desc-count" className="text-right text-caption text-fg-secondary mt-1">
          {description.length}/{descriptionMax}
        </p>
      </Field>

      {!hideCover && <ServiceCoverPicker form={formData} onChange={onFieldChange} locked={locked} />}
    </>
  );
}

BasicInfoFields.propTypes = {
  readOnlyLocked: PropTypes.bool,
  hideCover: PropTypes.bool,
  descriptionMax: PropTypes.number,
  locked: PropTypes.bool,
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  issue: issueShape,
};

/* ── Goals: learning scope + expected outcome ── */
export function ScopeOutcomeFields({ formData, onFieldChange }) {
  return (
    <div className="grid grid-cols-1 gap-4">
      <Field label="Giáo trình / Phạm vi kiến thức" htmlFor="service-scope">
        <Input
          id="service-scope"
          placeholder="Ví dụ: SGK Kết nối tri thức + đề nâng cao"
          value={formData.learningScope}
          onChange={(e) => onFieldChange('learningScope', e.target.value)}
        />
      </Field>
      <Field label="Cam kết đầu ra" htmlFor="service-outcome">
        <Input
          id="service-outcome"
          placeholder="Ví dụ: Nắm chắc căn bản sau 4 tuần"
          value={formData.expectedOutcome}
          onChange={(e) => onFieldChange('expectedOutcome', e.target.value)}
        />
      </Field>
    </div>
  );
}

ScopeOutcomeFields.propTypes = {
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
};

/* ── Demo video (uploaded MP4) ── */
export function TrialFields({ formData, onFieldChange, locked = false, disabled = false }) {
  return (
    <ServiceDemoVideoPicker
      form={formData}
      onChange={onFieldChange}
      locked={locked}
      disabled={disabled}
    />
  );
}

TrialFields.propTypes = {
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  locked: PropTypes.bool,
  disabled: PropTypes.bool,
};

/* ── Optional tags field (can be placed after description in create wizard) ── */
export function TagsField({ formData, onFieldChange, locked = false, issue = null }) {
  const tagsError = issue?.fieldId === 'service-tags' ? issue.message : undefined;
  return (
    <Field
      label="Các thẻ liên quan"
      htmlFor="service-tags"
      error={tagsError}
      hint={`Không bắt buộc — các thẻ cách nhau bằng dấu phẩy (tối đa ${TAGS_MAX}).`}
    >
      <Input
        id="service-tags"
        disabled={locked}
        placeholder="Thêm thẻ (ví dụ: IELTS, Giao tiếp, THPT...)"
        value={formData.tags}
        onChange={(e) => onFieldChange('tags', e.target.value)}
        state={tagsError ? 'error' : 'default'}
        aria-invalid={tagsError ? true : undefined}
        aria-describedby={tagsError ? 'service-tags-error' : 'service-tags-hint'}
      />
    </Field>
  );
}

TagsField.propTypes = {
  locked: PropTypes.bool,
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  issue: issueShape,
};

/* ── Subject: select (create) or locked box (edit) + category + optional tags ── */
export function SubjectFields({ formData, onFieldChange, subjects, editingService = null, locked = false, showTags = true, issue = null }) {
  const selectedSubject = subjects.find((s) => s.id === formData.subjectId);
  const categoryName =
    selectedSubject?.categoryName || editingService?.categoryName || '';
  const subjectError = issue?.fieldId === 'service-subject' ? issue.message : undefined;

  return (
    <>
      {!editingService ? (
        <Field label="Môn học" htmlFor="service-subject" required error={subjectError}>
          <Select
            id="service-subject"
            value={formData.subjectId}
            onChange={(e) => onFieldChange('subjectId', e.target.value)}
            state={subjectError ? 'error' : 'default'}
            aria-invalid={subjectError ? true : undefined}
            aria-describedby={subjectError ? 'service-subject-error' : undefined}
            required
          >
            <option value="" disabled>
              Chọn môn học
            </option>
            {subjects.map((sub) => (
              <option key={sub.id} value={sub.id}>
                {sub.name} ({sub.categoryName || 'Chung'})
              </option>
            ))}
          </Select>
        </Field>
      ) : (
        <div className="p-3 bg-neutral-50 rounded-brand-md border border-border flex justify-between items-center text-caption">
          <span className="text-fg-secondary">Môn học đã đăng ký (không đổi được):</span>
          <strong className="text-fg">{editingService.subjectName}</strong>
        </div>
      )}

      <Field label="Danh mục" htmlFor="service-category">
        <Input
          id="service-category"
          value={categoryName}
          placeholder="—"
          readOnly
          aria-readonly="true"
          className="bg-neutral-50"
          tabIndex={-1}
        />
      </Field>

      {showTags && <TagsField formData={formData} onFieldChange={onFieldChange} locked={locked} issue={issue} />}
    </>
  );
}

SubjectFields.propTypes = {
  locked: PropTypes.bool,
  showTags: PropTypes.bool,
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  subjects: PropTypes.arrayOf(
    PropTypes.shape({ id: PropTypes.string, name: PropTypes.string, categoryName: PropTypes.string })
  ).isRequired,
  editingService: PropTypes.shape({
    subjectName: PropTypes.string,
    categoryName: PropTypes.string,
  }),
  issue: issueShape,
};


/* ── Package terms: sessions, duration, price ── */
export function PackageTermsFields({ formData, onFieldChange, locked = false, issue = null }) {
  const sessions = Number(formData.totalSessions) || 0;
  const price = Number(formData.price) || 0;
  const pricePerSession = sessions > 0 ? Math.round(price / sessions) : 0;
  const sessionsError = issue?.fieldId === 'service-sessions' ? issue.message : undefined;
  const priceError = issue?.fieldId === 'service-price' ? issue.message : undefined;

  return (
    <>
      {locked && (
        <div className="p-3 bg-holding-subtle text-holding-strong rounded-brand-md text-caption" role="note">
          Gói đang tuyển sinh giữ nguyên học phí, số buổi và thời lượng.
          Tạm dừng tuyển sinh hoặc gỡ xuất bản trước khi thay đổi các thông tin này.
        </div>
      )}

      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label="Số buổi học" htmlFor="service-sessions" required error={sessionsError}>
          <SuffixInput
            id="service-sessions"
            type="number"
            min="1"
            max="100"
            suffix="buổi"
            disabled={locked}
            value={formData.totalSessions}
            onChange={(e) => onFieldChange('totalSessions', e.target.value)}
            state={sessionsError ? 'error' : 'default'}
            aria-invalid={sessionsError ? true : undefined}
            aria-describedby={sessionsError ? 'service-sessions-error' : undefined}
            required
          />
        </Field>
        <Field label="Thời lượng mỗi buổi" htmlFor="service-duration" required>
          <SuffixInput
            id="service-duration"
            type="number"
            min="30"
            step="15"
            max="240"
            suffix="phút"
            disabled={locked}
            value={formData.sessionDurationMinutes}
            onChange={(e) => onFieldChange('sessionDurationMinutes', e.target.value)}
            required
          />
        </Field>
      </div>

      <Field label="Giá gói học" htmlFor="service-price" required error={priceError}>
        <SuffixInput
          id="service-price"
          type="number"
          min="50000"
          step="50000"
          suffix="₫"
          disabled={locked}
          value={formData.price}
          onChange={(e) => onFieldChange('price', e.target.value)}
          state={priceError ? 'error' : 'default'}
          aria-invalid={priceError ? true : undefined}
          aria-describedby={priceError ? 'service-price-error' : undefined}
          required
        />
        {pricePerSession > 0 && (
          <p className="text-caption text-fg-secondary mt-1.5">
            Tương đương {pricePerSession.toLocaleString('vi-VN')} ₫/buổi
          </p>
        )}
      </Field>
    </>
  );
}

PackageTermsFields.propTypes = {
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  locked: PropTypes.bool,
  issue: issueShape,
};


/* ── Curriculum: per-session editors + audience + prerequisites ── */
export function CurriculumFields({ formData, onFieldChange, step = 4, issue = null }) {
  const [sectionOpen, setSectionOpen] = useState(true);
  const [openSessions, setOpenSessions] = useState({});
  const sessionsList = Array.isArray(formData.sessions) ? formData.sessions : [];
  const maxSessions = Number(formData.totalSessions) || 0;
  const packageDuration = Number(formData.sessionDurationMinutes) || 60;
  const sessionsHeadingError = issue?.fieldId === 'service-sessions-heading' ? issue.message : undefined;
  const audienceError = issue?.fieldId === 'service-audience' ? issue.message : undefined;
  const prereqError = issue?.fieldId === 'service-prereq' ? issue.message : undefined;
  const hasSessionIssue = Boolean(issue?.fieldId?.startsWith('service-session-') || sessionsHeadingError);
  const effectiveSectionOpen = sectionOpen || hasSessionIssue;

  const updateSession = (index, key, value) => {
    onFieldChange(
      'sessions',
      sessionsList.map((s, i) => (i === index ? { ...s, [key]: value } : s))
    );
  };
  const handleAddSession = () => {
    if (sessionsList.length >= maxSessions) return;
    const next = [...sessionsList, { ...EMPTY_SESSION }];
    onFieldChange('sessions', next);
    setOpenSessions((prev) => ({ ...prev, [next.length - 1]: true }));
  };
  const handleRemoveSession = (index) => {
    // sessionIndex is positional, so it recomputes automatically on submit.
    onFieldChange(
      'sessions',
      sessionsList.filter((_, i) => i !== index)
    );
    setOpenSessions((prev) => {
      const next = {};
      Object.keys(prev).forEach((k) => {
        const n = Number(k);
        if (Number.isNaN(n) || n === index || !prev[k]) return;
        next[n > index ? n - 1 : n] = true;
      });
      return next;
    });
  };
  const toggleSession = (index) => {
    setOpenSessions((prev) => ({ ...prev, [index]: !prev[index] }));
  };

  return (
    <>
      <div className="flex items-center justify-between gap-2">
        <div id="service-sessions-heading" tabIndex={-1} className="focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring rounded">
          <SectionTitle step={step}>Nội dung từng buổi</SectionTitle>
        </div>
        <button
          type="button"
          onClick={() => setSectionOpen((v) => !v)}
          aria-expanded={effectiveSectionOpen}
          aria-label={effectiveSectionOpen ? 'Thu gọn nội dung từng buổi' : 'Mở rộng nội dung từng buổi'}
          className="w-7 h-7 rounded-full bg-neutral-50 border border-border flex items-center justify-center text-fg-secondary hover:text-fg shrink-0"
        >
          <Icon name={effectiveSectionOpen ? 'expand_less' : 'expand_more'} size="sm" />
        </button>
      </div>
      {sessionsHeadingError && (
        <p id="service-sessions-heading-error" role="alert" className="text-body-reg font-medium text-danger-strong">
          {sessionsHeadingError}
        </p>
      )}

      {effectiveSectionOpen && (
      <>
      <div className="space-y-2.5">
        {sessionsList.map((s, i) => {
          const sessionTitleId = `service-session-${i}-title`;
          const sessionTitleError = issue?.fieldId === sessionTitleId ? issue.message : undefined;
          const isOpen = Boolean(openSessions[i]) || Boolean(sessionTitleError);
          const label = (s.title || '').trim() || 'Chưa đặt tên';
          return (
            <div key={i} className={cn('border rounded-brand-md overflow-hidden', sessionTitleError ? 'border-danger-strong' : 'border-border')}>
              <div className="flex items-center gap-1 pl-2.5 pr-1.5 py-1.5">
                <button
                  type="button"
                  onClick={() => toggleSession(i)}
                  aria-expanded={isOpen}
                  aria-label={`${isOpen ? 'Thu gọn' : 'Mở rộng'} buổi ${i + 1}`}
                  className="flex-1 min-w-0 flex items-center gap-1.5 text-left py-1"
                >
                  <span className="text-caption font-bold text-fg truncate">
                    Buổi {i + 1} — {label}
                  </span>
                  <Icon name={isOpen ? 'expand_less' : 'expand_more'} size="xs" className="shrink-0 text-fg-secondary" />
                </button>
                <button
                  type="button"
                  onClick={() => handleRemoveSession(i)}
                  aria-label={`Xóa buổi ${i + 1}`}
                  title={`Xóa buổi ${i + 1}`}
                  className="w-7 h-7 rounded-full flex items-center justify-center text-fg-secondary hover:text-danger-strong hover:bg-danger-subtle shrink-0"
                >
                  <Icon name="delete" size="xs" />
                </button>
              </div>
              {isOpen && (
                <div className="px-2.5 pb-3 pt-2 space-y-3 border-t border-border">
                  <Field label={`Tiêu đề buổi ${i + 1}`} htmlFor={sessionTitleId} required error={sessionTitleError}>
                    <Input
                      id={sessionTitleId}
                      maxLength={120}
                      placeholder="Ví dụ: Ôn tập thì hiện tại đơn"
                      value={s.title}
                      onChange={(e) => updateSession(i, 'title', e.target.value)}
                      state={sessionTitleError ? 'error' : 'default'}
                      aria-invalid={sessionTitleError ? true : undefined}
                      aria-describedby={sessionTitleError ? `${sessionTitleId}-error` : undefined}
                    />
                  </Field>
                  <Field label="Thời lượng" htmlFor={`service-session-${i}-duration`}>
                    <SuffixInput
                      id={`service-session-${i}-duration`}
                      type="number"
                      min="15"
                      max="240"
                      step="5"
                      suffix="phút"
                      placeholder={String(packageDuration)}
                      value={s.durationMinutes}
                      onChange={(e) => updateSession(i, 'durationMinutes', e.target.value)}
                    />
                  </Field>
                  <Field label="Mô tả buổi học" htmlFor={`service-session-${i}-desc`}>
                    <Textarea
                      id={`service-session-${i}-desc`}
                      rows={3}
                      placeholder="Nội dung chính của buổi học…"
                      value={s.description}
                      onChange={(e) => updateSession(i, 'description', e.target.value)}
                    />
                  </Field>
                  <Field
                    label="Trọng tâm kiến thức"
                    htmlFor={`service-session-${i}-topics`}
                    hint="Không bắt buộc — các ý cách nhau bằng dấu phẩy."
                  >
                    <Input
                      id={`service-session-${i}-topics`}
                      placeholder="Ví dụ: Từ vựng, Luyện nghe, Bài tập"
                      value={s.keyTopicsText}
                      onChange={(e) => updateSession(i, 'keyTopicsText', e.target.value)}
                    />
                  </Field>
                </div>
              )}
            </div>
          );
        })}
        {sessionsList.length === 0 && (
          <p className="text-caption text-fg-secondary bg-neutral-50 border border-dashed border-border rounded-brand-md p-3">
            Chưa có buổi học chi tiết. Nhấn &ldquo;Thêm buổi&rdquo; để mô tả nội dung từng buổi cho học viên.
          </p>
        )}
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={handleAddSession}
          disabled={maxSessions > 0 && sessionsList.length >= maxSessions}
          icon={<Icon name="add" size="xs" />}
          className="w-full"
        >
          Thêm buổi
          {maxSessions > 0 && ` (${sessionsList.length}/${maxSessions})`}
        </Button>
      </div>

      <Field
        label="Đối tượng phù hợp"
        htmlFor="service-audience"
        error={audienceError}
        hint={`Không bắt buộc — mỗi dòng một đối tượng (tối đa ${AUDIENCE_MAX}).`}
      >
        <Textarea
          id="service-audience"
          rows={3}
          placeholder={'Ví dụ:\nHọc sinh mất gốc cần lấy lại căn bản\nNgười đi làm cần giao tiếp công việc'}
          value={formData.targetAudienceText || ''}
          onChange={(e) => onFieldChange('targetAudienceText', e.target.value)}
          state={audienceError ? 'error' : 'default'}
          aria-invalid={audienceError ? true : undefined}
          aria-describedby={audienceError ? 'service-audience-error' : 'service-audience-hint'}
        />
      </Field>

      <Field
        label="Điều kiện tiên quyết"
        htmlFor="service-prereq"
        error={prereqError}
        hint={`Không bắt buộc — mỗi dòng một điều kiện (tối đa ${AUDIENCE_MAX}).`}
      >
        <Textarea
          id="service-prereq"
          rows={3}
          placeholder={'Ví dụ:\nĐã nắm bảng chữ cái và phát âm cơ bản\nCó laptop và tai nghe để học online'}
          value={formData.prerequisitesText || ''}
          onChange={(e) => onFieldChange('prerequisitesText', e.target.value)}
          state={prereqError ? 'error' : 'default'}
          aria-invalid={prereqError ? true : undefined}
          aria-describedby={prereqError ? 'service-prereq-error' : 'service-prereq-hint'}
        />
      </Field>
      </>
      )}
    </>
  );
}

CurriculumFields.propTypes = {
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  step: PropTypes.number,
  issue: issueShape,
};


/* ── FAQs ── */
export function FaqFields({ formData, onFieldChange, issue = null }) {
  const faqList = Array.isArray(formData.faqs) ? formData.faqs : [];
  const faqListError = issue?.fieldId === 'service-faq-label' ? issue.message : undefined;

  const updateFaq = (index, key, value) => {
    onFieldChange(
      'faqs',
      faqList.map((f, i) => (i === index ? { ...f, [key]: value } : f))
    );
  };
  const handleAddFaq = () => {
    if (faqList.length >= FAQ_MAX) return;
    onFieldChange('faqs', [...faqList, { ...EMPTY_FAQ }]);
  };
  const handleRemoveFaq = (index) => {
    onFieldChange(
      'faqs',
      faqList.filter((_, i) => i !== index)
    );
  };

  return (
    <div className="space-y-2.5">
      <p
        className="text-caption font-bold text-fg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring rounded"
        id="service-faq-label"
        tabIndex={-1}
      >
        Câu hỏi thường gặp
      </p>
      {faqListError && (
        <p id="service-faq-label-error" role="alert" className="text-body-reg font-medium text-danger-strong">
          {faqListError}
        </p>
      )}
      {faqList.map((f, i) => {
        const qId = `service-faq-${i}-q`;
        const aId = `service-faq-${i}-a`;
        const qError = issue?.fieldId === qId ? issue.message : undefined;
        const aError = issue?.fieldId === aId ? issue.message : undefined;
        return (
        <div key={i} className={cn('border rounded-brand-md p-2.5 space-y-2.5', qError || aError ? 'border-danger-strong' : 'border-border')} role="group" aria-label={`Câu hỏi thường gặp ${i + 1}`}>
          <div className="flex items-center justify-between gap-2">
            <span className="text-caption font-bold text-fg-secondary">Mục {i + 1}</span>
            <button
              type="button"
              onClick={() => handleRemoveFaq(i)}
              aria-label={`Xóa mục hỏi đáp ${i + 1}`}
              title={`Xóa mục hỏi đáp ${i + 1}`}
              className="w-7 h-7 rounded-full flex items-center justify-center text-fg-secondary hover:text-danger-strong hover:bg-danger-subtle shrink-0"
            >
              <Icon name="delete" size="xs" />
            </button>
          </div>
          <Field label="Câu hỏi" htmlFor={qId} required error={qError}>
            <Input
              id={qId}
              maxLength={200}
              placeholder="Ví dụ: Cần chuẩn bị gì trước buổi học?"
              value={f.question}
              onChange={(e) => updateFaq(i, 'question', e.target.value)}
              state={qError ? 'error' : 'default'}
              aria-invalid={qError ? true : undefined}
              aria-describedby={qError ? `${qId}-error` : undefined}
            />
          </Field>
          <Field label="Câu trả lời" htmlFor={aId} required error={aError}>
            <Textarea
              id={aId}
              rows={2}
              placeholder="Câu trả lời dành cho học viên…"
              value={f.answer}
              onChange={(e) => updateFaq(i, 'answer', e.target.value)}
              state={aError ? 'error' : 'default'}
              aria-invalid={aError ? true : undefined}
              aria-describedby={aError ? `${aId}-error` : undefined}
            />
          </Field>
        </div>
        );
      })}
      {faqList.length === 0 && (
        <p className="text-caption text-fg-secondary bg-neutral-50 border border-dashed border-border rounded-brand-md p-3">
          Chưa có câu hỏi nào. Thêm các câu hỏi học viên hay thắc mắc để tăng tỉ lệ đăng ký.
        </p>
      )}
      <Button
        type="button"
        variant="outline"
        size="sm"
        onClick={handleAddFaq}
        disabled={faqList.length >= FAQ_MAX}
        icon={<Icon name="add" size="xs" />}
        className="w-full"
        aria-labelledby="service-faq-label"
      >
        Thêm câu hỏi
        {` (${faqList.length}/${FAQ_MAX})`}
      </Button>
    </div>
  );
}

FaqFields.propTypes = {
  formData: formDataShape.isRequired,
  onFieldChange: PropTypes.func.isRequired,
  issue: issueShape,
};
